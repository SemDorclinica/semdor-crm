"""Versioned code deployment. Private data/configuration never enter a release."""
import argparse
import contextlib
import hashlib
import importlib.util
import json
import os
from pathlib import Path, PurePosixPath
import queue
import re
import shutil
import signal
import subprocess
import tempfile
import threading

spec = importlib.util.spec_from_file_location('crm_backup_release', Path(__file__).with_name('crm-backup.py'))
backup = importlib.util.module_from_spec(spec)
spec.loader.exec_module(backup)
FORMAT = 'semdor-crm-release-v1'
SCHEMA = 'crm-v1'
RELEASE_ID = re.compile(r'[a-f0-9]{12}-[a-f0-9]{12}')
RESERVED = re.compile(r'(con|prn|aux|nul|com[0-9]|lpt[0-9])(?:\..*)?', re.I)

class ReleaseError(Exception):
    pass

def canonical(value):
    return json.dumps(value, sort_keys=True, separators=(',', ':'), ensure_ascii=True).encode()

def digest_value(value):
    return hashlib.sha256(canonical(value)).hexdigest()

def allowed(name):
    p = PurePosixPath(name)
    if str(p) != name or len(name) > 240 or not p.parts or any(
        not re.fullmatch(r'[A-Za-z0-9_.-]{1,120}', part) or part in ('.', '..')
        or part.endswith('.') or RESERVED.fullmatch(part) for part in p.parts):
        return False
    if len(p.parts) == 1:
        return name in ('appsettings.json', 'Clinica.Crm.deps.json', 'Clinica.Crm.runtimeconfig.json') or p.suffix in ('.dll', '.pdb')
    if p.parts[0] == 'wwwroot':
        if name == 'wwwroot/message-library.json': return True
        return all(part.lower() not in ('data', 'keys', 'secrets', 'media', 'uploads', 'logs') for part in p.parts) and p.suffix.lower() in ('.html', '.css', '.js', '.svg', '.png', '.jpg', '.jpeg', '.webp', '.ico', '.woff', '.woff2')
    return p.parts[0] == 'runtimes' and p.suffix in ('.dll', '.so', '.dylib', '.a')

def files_in(directory):
    root = backup.safe_path(directory)
    if not root.is_dir(): raise ReleaseError('Diretório de aplicação indisponível.')
    files = []
    def walk(folder):
        for path in folder.iterdir():
            backup.safe_path(path)
            if path.is_dir(): walk(path)
            else: files.append(backup.regular(path))
    walk(root)
    return {p.relative_to(root).as_posix(): p for p in files}

def validate_assets(root, inventory):
    required = {'Clinica.Crm.dll', 'Clinica.Crm.deps.json', 'Clinica.Crm.runtimeconfig.json', 'appsettings.json', 'wwwroot/index.html', 'wwwroot/app.js', 'wwwroot/style.css'}
    if not required <= inventory.keys() or any(not allowed(n) for n in inventory) or len({n.lower() for n in inventory}) != len(inventory):
        raise ReleaseError('Publicação contém arquivos ausentes, privados ou fora do contrato.')
    settings = backup.read_json(root / 'appsettings.json', 65536)
    if not isinstance(settings, dict) or set(settings) - {'Logging', 'AllowedHosts'} or settings.get('AllowedHosts') not in ('*','localhost;127.0.0.1'):
        raise ReleaseError('appsettings.json deve conter somente configuração pública padrão.')
    logging = settings.get('Logging', {})
    if not isinstance(logging, dict) or set(logging) - {'LogLevel'} or not isinstance(logging.get('LogLevel', {}), dict) or any(
        not isinstance(key, str) or not re.fullmatch(r'[A-Za-z.]{1,100}', key) or value not in ('Trace','Debug','Information','Warning','Error','Critical','None')
        for key, value in logging.get('LogLevel', {}).items()):
        raise ReleaseError('Configuração pública de logs inválida.')
    runtime = backup.read_json(root / 'Clinica.Crm.runtimeconfig.json', 65536).get('runtimeOptions', {})
    frameworks = runtime.get('frameworks', [])
    if runtime.get('tfm') != 'net8.0' or {f.get('name') for f in frameworks} != {'Microsoft.NETCore.App', 'Microsoft.AspNetCore.App'} or any(not str(f.get('version', '')).startswith('8.0.') for f in frameworks):
        raise ReleaseError('Use publicação framework-dependent .NET 8, sem apphost.')

def pack(published, destination, commit):
    root = backup.safe_path(published)
    if not re.fullmatch(r'[a-f0-9]{40}', commit): raise ReleaseError('Informe o commit completo da versão.')
    inventory = files_in(root); validate_assets(root, inventory)
    records = [{'path': n, 'size': p.stat().st_size, 'sha256': backup.digest(p)} for n, p in sorted(inventory.items())]
    payload = {'format': FORMAT, 'schema': SCHEMA, 'commit': commit, 'files': records}
    manifest = dict(payload, releaseId=commit[:12] + '-' + digest_value(payload)[:12])
    destination, temporary = backup.temporary_destination(destination, root)
    try:
        app = temporary / 'app'; app.mkdir()
        for name, source in inventory.items():
            target = app / name; target.parent.mkdir(parents=True, exist_ok=True); shutil.copyfile(source, target)
        (temporary / 'release.json').write_bytes(canonical(manifest))
        verify(temporary)
        temporary.rename(destination)
    finally:
        if temporary.exists(): backup.cleanup(temporary)
    return {'releaseId': manifest['releaseId'], 'manifestSha256': backup.digest(destination / 'release.json'), 'files': len(records)}

def verify(package, expected_hash=None):
    root = backup.safe_path(package)
    if set(p.name for p in root.iterdir()) != {'app', 'release.json'}: raise ReleaseError('Pacote contém itens não previstos.')
    actual_hash = backup.digest(root / 'release.json')
    if expected_hash and (not re.fullmatch(r'[a-f0-9]{64}', expected_hash) or expected_hash != actual_hash): raise ReleaseError('Hash do manifesto não confere.')
    manifest = backup.read_json(root / 'release.json', 2_000_000)
    if not isinstance(manifest, dict) or set(manifest) != {'format','schema','commit','files','releaseId'} or manifest['format'] != FORMAT or manifest['schema'] != SCHEMA or not re.fullmatch(r'[a-f0-9]{40}', manifest['commit']):
        raise ReleaseError('Manifesto de versão inválido.')
    payload = {k: manifest[k] for k in ('format','schema','commit','files')}
    if manifest['releaseId'] != manifest['commit'][:12] + '-' + digest_value(payload)[:12]: raise ReleaseError('Identidade da versão não confere.')
    records = manifest['files']
    if not isinstance(records, list) or not 1 <= len(records) <= 5000: raise ReleaseError('Inventário de versão inválido.')
    inventory = files_in(root / 'app'); validate_assets(root / 'app', inventory)
    names = []
    for item in records:
        if not isinstance(item, dict) or set(item) != {'path','size','sha256'} or not isinstance(item['path'], str) or not allowed(item['path']) or type(item['size']) is not int or not 0 <= item['size'] <= 500_000_000 or not isinstance(item['sha256'], str) or not re.fullmatch(r'[a-f0-9]{64}', item['sha256']): raise ReleaseError('Item do manifesto inválido.')
        names.append(item['path'])
        path = inventory.get(item['path'])
        if not path or path.stat().st_size != item['size'] or backup.digest(path) != item['sha256']: raise ReleaseError('Arquivo alterado ou ausente.')
    if names != sorted(inventory) or len(set(n.lower() for n in names)) != len(names): raise ReleaseError('Inventário não corresponde à publicação.')
    return manifest

@contextlib.contextmanager
def lease(installation):
    root = backup.safe_path(installation); root.mkdir(parents=True, exist_ok=True)
    path = backup.safe_path(root / '.deployment.lock')
    with path.open('a+b') as file:
        if file.tell() == 0: file.write(b'0'); file.flush()
        file.seek(0)
        try:
            if os.name == 'nt':
                import msvcrt
                msvcrt.locking(file.fileno(), msvcrt.LK_NBLCK, 1)
            else:
                import fcntl
                fcntl.flock(file.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError: raise ReleaseError('Instalação em uso. Pare o serviço antes de trocar a versão.') from None
        try: yield root
        finally:
            file.seek(0)
            if os.name == 'nt': msvcrt.locking(file.fileno(), msvcrt.LK_UNLCK, 1)
            else: fcntl.flock(file.fileno(), fcntl.LOCK_UN)

def stage(package, installation, expected_hash):
    manifest = verify(package, expected_hash)
    with lease(installation) as root:
        releases = backup.safe_path(root / 'releases'); releases.mkdir(exist_ok=True)
        destination, temporary = backup.temporary_destination(releases / manifest['releaseId'], package)
        try:
            shutil.copytree(package, temporary, dirs_exist_ok=True)
            verify(temporary, expected_hash)
            temporary.rename(destination)
        finally:
            if temporary.exists(): backup.cleanup(temporary)
    return {'releaseId': manifest['releaseId'], 'staged': True}

def configuration(path, installation):
    path = backup.regular(path); root = backup.safe_path(installation)
    if path.is_relative_to(root): raise ReleaseError('Configuração privada deve ficar fora da instalação.')
    values = {}
    for raw in path.read_text(encoding='utf-8-sig').splitlines():
        if not raw.strip() or raw.lstrip().startswith('#'): continue
        key, separator, value = raw.partition('=')
        if not separator or not re.fullmatch(r'[A-Z][A-Z0-9_]*|AllowedHosts', key) or key in values: raise ReleaseError('Configuração privada inválida; use KEY=VALUE sem expansão.')
        values[key] = value
    if values.get('CRM_PROFILE') != 'production' or values.get('CRM_DEMO') != 'false' or values.get('ASPNETCORE_ENVIRONMENT') != 'Production' or values.get('CRM_SEND_ENABLED', 'false') not in ('true','false'): raise ReleaseError('Configuração deve declarar produção e política de envio.')
    urls = values.get('ASPNETCORE_URLS', '').split(';')
    if not urls or any(not re.fullmatch(r'http://127\.0\.0\.1:[0-9]{1,5}', u) or not 1 <= int(u.rsplit(':',1)[1]) <= 65535 for u in urls): raise ReleaseError('Configure listeners locais explícitos atrás do proxy HTTPS.')
    paths = []
    for key in ('CRM_DATA_DIR','CRM_KEYS_DIR','CRM_AGENTS_FILE'):
        if not values.get(key) or not Path(values[key]).is_absolute(): raise ReleaseError('Caminhos persistentes devem ser absolutos.')
        private = backup.safe_path(values[key])
        if private.is_relative_to(root) or root.is_relative_to(private): raise ReleaseError('Dados, chaves e contas devem ficar fora da instalação.')
        paths.append(os.path.normcase(str(private)))
    for key in ('CRM_INFOBIP_ENV','CRM_KEY_CERTIFICATE_FILE'):
        if values.get(key):
            private = backup.regular(values[key])
            if not Path(values[key]).is_absolute() or private.is_relative_to(root): raise ReleaseError('Arquivos privados devem ficar fora da instalação.')
    env = {k:v for k,v in os.environ.items() if not k.upper().startswith(('CRM_', 'INFOBIP_', 'ASPNETCORE_')) and k not in ('DOTNET_STARTUP_HOOKS', 'AllowedHosts')}
    env.update(values); env['CRM_REQUIRE_EXISTING_DATABASE'] = 'true'
    return env, digest_value(paths)

def state(root):
    path = backup.safe_path(root / 'state.json')
    if not path.exists(): return None
    value = backup.read_json(path, 65536)
    if not isinstance(value, dict) or set(value) != {'current','previous','binding','generation','schema','backupManifestSha256'} or value['schema'] != SCHEMA or not isinstance(value['current'], str) or not RELEASE_ID.fullmatch(value['current']) or value['previous'] is not None and (not isinstance(value['previous'], str) or not RELEASE_ID.fullmatch(value['previous'])) or type(value['generation']) is not int or value['generation'] < 1 or not re.fullmatch(r'[a-f0-9]{64}', value['binding']) or not re.fullmatch(r'[a-f0-9]{64}', value['backupManifestSha256']): raise ReleaseError('Estado de implantação inválido.')
    return value

def release(root, ident):
    if not isinstance(ident, str) or not RELEASE_ID.fullmatch(ident): raise ReleaseError('Versão inválida.')
    package = backup.safe_path(root / 'releases' / ident)
    if verify(package)['releaseId'] != ident: raise ReleaseError('Diretório e identidade não conferem.')
    return package / 'app'

def offline(dotnet, app, env, command):
    paused = dict(env, CRM_SEND_ENABLED='false')
    process = subprocess.run([dotnet, str(app / 'Clinica.Crm.dll'), command], cwd=app, env=paused, capture_output=True, timeout=30)
    if process.returncode != 0 or process.stdout.strip() != b'{"status":"ready","schema":"crm-v1","assistant":"observer"}': raise ReleaseError('Pré-validação recusada. Confira configuração, banco, Jade e serviço parado.')

@contextlib.contextmanager
def data_lease(dotnet, app, env):
    paused = dict(env, CRM_SEND_ENABLED='false')
    child = subprocess.Popen([dotnet, str(app / 'Clinica.Crm.dll'), '--crm-hold-installation'], cwd=app, env=paused, stdin=subprocess.PIPE, stdout=subprocess.PIPE, stderr=subprocess.DEVNULL)
    lines = queue.Queue()
    threading.Thread(target=lambda: lines.put(child.stdout.readline(65536)), daemon=True).start()
    try:
        try: ready = lines.get(timeout=30)
        except queue.Empty: raise ReleaseError('Pré-validação excedeu o prazo.') from None
        if child.poll() is not None or ready.strip() != b'{"status":"ready","schema":"crm-v1","assistant":"observer"}': raise ReleaseError('Pré-validação recusada. Confira banco, Jade e serviço parado.')
        yield child
    finally:
        try: child.communicate(b'release\n', timeout=5)
        except (subprocess.TimeoutExpired, BrokenPipeError): child.kill(); child.communicate(timeout=5)

def write_state(root, value):
    target = backup.safe_path(root / 'state.json')
    descriptor, name = tempfile.mkstemp(prefix='.crm-state-', dir=root)
    temporary = backup.safe_path(name)
    try:
        with os.fdopen(descriptor, 'wb') as file: file.write(canonical(value)); file.flush(); os.fsync(file.fileno())
        os.replace(temporary, target)
    finally:
        if temporary.exists(): temporary.unlink()

def initialize(installation, ident, config, dotnet):
    with lease(installation) as root:
        if state(root) is not None: raise ReleaseError('Instalação já possui versão selecionada.')
        env, _ = configuration(config, root)
        offline(dotnet, release(root, ident), env, '--crm-initialize-installation')
    return {'initialized': True, 'assistant': 'observer', 'sendingEnabled': False}

def select(installation, ident, config, destination, dotnet, rollback=False):
    with lease(installation) as root:
        previous = state(root); env, binding = configuration(config, root)
        if previous and previous['binding'] != binding: raise ReleaseError('Dados, chaves ou contas não correspondem à instalação selecionada.')
        if rollback:
            if not previous or not previous['previous']: raise ReleaseError('Não há versão anterior para reverter.')
            ident = previous['previous']
        app = release(root, ident)
        if previous:
            if previous['current'] == ident: return {'current': ident, 'changed': False}
        destination = backup.safe_path(destination)
        if destination.is_relative_to(root) or root.is_relative_to(destination) or destination.is_relative_to(backup.safe_path(env['CRM_KEYS_DIR'])): raise ReleaseError('Backup privado deve ficar fora da aplicação e das chaves.')
        with data_lease(dotnet, app, env) as guard:
            backup.create_backup(env['CRM_DATA_DIR'], destination)
            backup.verify_backup(destination)
            if guard.poll() is not None: raise ReleaseError('Reserva da instalação expirou; versão preservada.')
            next_state = {'current': ident, 'previous': previous['current'] if previous else None,
                          'binding': binding, 'generation': (previous['generation'] if previous else 0) + 1,
                          'schema': SCHEMA, 'backupManifestSha256': backup.digest(destination / 'manifest.json')}
            write_state(root, next_state)
    return {'current': ident, 'previous': next_state['previous'], 'changed': True, 'backupVerified': True, 'dataRestored': False}

def run(installation, config, dotnet):
    with lease(installation) as root:
        selected = state(root)
        if not selected: raise ReleaseError('Selecione uma versão antes de iniciar.')
        env, binding = configuration(config, root)
        if selected['binding'] != binding: raise ReleaseError('Configuração persistente não corresponde à instalação.')
        app = release(root, selected['current']); offline(dotnet, app, env, '--crm-check-installation')
        child = subprocess.Popen([dotnet, str(app / 'Clinica.Crm.dll')], cwd=app, env=env)
        prior = signal.getsignal(signal.SIGTERM)
        signal.signal(signal.SIGTERM, lambda *_: child.terminate() if child.poll() is None else None)
        try: return child.wait()
        except KeyboardInterrupt:
            if child.poll() is None: child.terminate()
            return child.wait(timeout=30)
        finally: signal.signal(signal.SIGTERM, prior)

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest='command', required=True)
    p = commands.add_parser('pack'); p.add_argument('--published', required=True); p.add_argument('--destination', required=True); p.add_argument('--commit', required=True)
    p = commands.add_parser('verify'); p.add_argument('--package', required=True); p.add_argument('--manifest-sha256', required=True)
    p = commands.add_parser('stage'); p.add_argument('--package', required=True); p.add_argument('--installation', required=True); p.add_argument('--manifest-sha256', required=True)
    for command in ('initialize', 'select', 'rollback', 'run'):
        p = commands.add_parser(command); p.add_argument('--installation', required=True); p.add_argument('--configuration', required=True); p.add_argument('--dotnet', default='dotnet')
        if command in ('initialize','select'): p.add_argument('--release-id', required=True)
        if command in ('select','rollback'): p.add_argument('--backup-destination', required=True)
    args = parser.parse_args()
    try:
        if args.command == 'pack': result = pack(args.published, args.destination, args.commit)
        elif args.command == 'verify': result = {'releaseId': verify(args.package, args.manifest_sha256)['releaseId'], 'verified': True}
        elif args.command == 'stage': result = stage(args.package, args.installation, args.manifest_sha256)
        elif args.command == 'initialize': result = initialize(args.installation, args.release_id, args.configuration, args.dotnet)
        elif args.command == 'run': return run(args.installation, args.configuration, args.dotnet)
        else: result = select(args.installation, getattr(args,'release_id',None), args.configuration, args.backup_destination, args.dotnet, args.command == 'rollback')
        print(json.dumps(result, ensure_ascii=False)); return 0
    except (ReleaseError, backup.BackupError) as error: print(json.dumps({'error': str(error)}, ensure_ascii=False)); return 1
    except (OSError, ValueError, TypeError, KeyError, AttributeError, subprocess.SubprocessError): print(json.dumps({'error': 'Operação não concluída. Confira arquivos privados, runtime, versão e serviço parado.'})); return 1

if __name__ == '__main__': raise SystemExit(main())
