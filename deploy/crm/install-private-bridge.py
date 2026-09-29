"""Install the authorized private CRM bridge; never migrate or test-write clinical data."""
import hashlib, json, os, pwd, shutil, subprocess, tarfile, time, urllib.request, urllib.error
from pathlib import Path

STAGE = Path('/home/clinica-admin/crm-stage')
DEST = Path('/opt/clinica-crm-bridge')
EXPECTED = 'd344170783ce8c6c8554015f82e1628f11850f2f34fd66d6b1a4225de01f05d0'
UNIT = 'clinica-crm-bridge.service'
os.umask(0o077)

def run(args):
    result = subprocess.run(args, capture_output=True, text=True)
    if result.returncode:
        raise RuntimeError('Falha na etapa: ' + args[0] + ' (detalhes privados omitidos)')
    return result.stdout.strip()

def sql(command):
    return run(['runuser','-u','postgres','--','psql','-X','-q','-t','-A','-p','45432','-d','clinica','-v','ON_ERROR_STOP=1','-c',command])

def install():
    if os.geteuid() != 0: raise RuntimeError('Requer root')
    if DEST.exists() or Path('/etc/systemd/system/'+UNIT).exists():
        raise RuntimeError('Instalacao existente: nao sobrescrever automaticamente')
    if str(Path('/opt/clinica-tablet/current').resolve()) != '/opt/clinica-tablet/releases/tablet-continuidade-d026c403ab72-f4fa1ef17826':
        raise RuntimeError('A versao da clinica mudou')
    if sql('SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 1') != '20260928211121_ChecagemNaoExecutavel':
        raise RuntimeError('A estrutura da clinica mudou')
    if sql("SELECT count(*) FROM pg_roles WHERE rolname='clinica-crm'") != '0':
        raise RuntimeError('Conta do banco ja existe')
    if run(['ss','-ltnH','sport = :5190']): raise RuntimeError('Porta privada ocupada')
    archive = STAGE/'bridge-linux.tar.gz'
    if hashlib.sha256(archive.read_bytes()).hexdigest() != EXPECTED:
        raise RuntimeError('Pacote nao corresponde ao revisado')
    secret = dict(line.split('=',1) for line in (STAGE/'agenda.env').read_text().splitlines() if '=' in line)
    key = secret['CRM_CLINIC_KEY']
    if len(key)<32 or any(c not in 'ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/=' for c in key):
        raise RuntimeError('Chave invalida')
    run(['useradd','--system','--home-dir','/nonexistent','--shell','/usr/sbin/nologin','--user-group','clinica-crm'])
    DEST.mkdir(mode=0o755)
    DEST.chmod(0o755)
    release=DEST/'releases'/'20260929-d026c403-crm1'
    release.mkdir(parents=True,mode=0o755)
    release.chmod(0o755)
    (DEST/'releases').chmod(0o755)
    with tarfile.open(archive,'r:gz') as tar:
        for item in tar.getmembers():
            target = (release/item.name).resolve()
            if not target.is_relative_to(release): raise RuntimeError('Caminho invalido no pacote')
            if not (item.isdir() or item.isfile()): raise RuntimeError('Tipo de arquivo inesperado')
        tar.extractall(release,filter='data')
    for path in release.rglob('*'):
        path.chmod(0o755 if path.is_dir() else 0o644)
    (release/'Clinica.Crm.Bridge').chmod(0o755)
    config=Path('/etc/clinica-crm-bridge')
    config.mkdir(mode=0o700)
    (config/'bridge.env').write_text('ASPNETCORE_ENVIRONMENT=Production\nCRM_BRIDGE_KEY='+key+'\nConnectionStrings__Clinica="Host=/var/run/postgresql;Port=45432;Database=clinica;Username=clinica-crm;Pooling=true;Maximum Pool Size=5;Timeout=10;Command Timeout=20"\nTZ=America/Sao_Paulo\n')
    (config/'bridge.env').chmod(0o600)
    sql('''BEGIN;
CREATE ROLE "clinica-crm" LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE NOREPLICATION CONNECTION LIMIT 8;
GRANT CONNECT ON DATABASE clinica TO "clinica-crm";
GRANT USAGE ON SCHEMA public TO "clinica-crm";
GRANT SELECT ON "Agendamentos","Pacientes","Profissionais","Salas","Especialidades","ContatosCampanha","Auditoria" TO "clinica-crm";
GRANT UPDATE ("Status") ON "Agendamentos" TO "clinica-crm";
GRANT INSERT, UPDATE ON "ContatosCampanha" TO "clinica-crm";
GRANT INSERT ON "Auditoria" TO "clinica-crm";
DO $grant$ DECLARE seq text; tab text; BEGIN
  FOREACH tab IN ARRAY ARRAY['ContatosCampanha','Auditoria'] LOOP
    seq := pg_get_serial_sequence(format('%I',tab),'Id');
    IF seq IS NOT NULL THEN EXECUTE format('GRANT USAGE ON SEQUENCE %s TO "clinica-crm"',seq); END IF;
  END LOOP;
END $grant$;
COMMIT;''')
    run(['runuser','-u','clinica-crm','--','psql','-X','-q','-t','-A','-p','45432','-d','clinica','-v','ON_ERROR_STOP=1','-c','SELECT 1 FROM "Agendamentos" LIMIT 0'])
    (DEST/'current').symlink_to(release,target_is_directory=True)
    unit=Path('/etc/systemd/system')/UNIT
    shutil.copyfile(STAGE/UNIT,unit); unit.chmod(0o644)
    run(['systemctl','daemon-reload'])
    run(['systemctl','start',UNIT])
    snapshot=None
    for attempt in range(25):
        try:
            req=urllib.request.Request('http://127.0.0.1:5190/crm/snapshot',headers={'Authorization':'Bearer '+key})
            with urllib.request.urlopen(req,timeout=20) as res: snapshot=json.load(res)
            break
        except Exception: time.sleep(1)
    if snapshot is None:
        run(['systemctl','stop',UNIT])
        raise RuntimeError('Servico interrompido: consulta real nao passou. Configuracao preservada para diagnostico privado.')
    unauth=0
    try: urllib.request.urlopen('http://127.0.0.1:5190/crm/snapshot',timeout=5)
    except urllib.error.HTTPError as ex: unauth=ex.code
    if unauth!=401: raise RuntimeError('Verificacao de autenticacao falhou')
    run(['systemctl','enable',UNIT])
    report={'service':UNIT,'status':run(['systemctl','is-active',UNIT]),'listener':run(['ss','-ltnH','sport = :5190']),
      'appointments':len(snapshot['appointments']),'specialties':len(snapshot['specialties']),
      'unauthenticated_http':unauth,'clinical_records_changed':False,'reminders_activated':False,
      'portal_status':run(['systemctl','is-active','clinica-tablet.service']),'release':str(release)}
    (STAGE/'installation-report.json').write_text(json.dumps(report,indent=2))
    (STAGE/'installation-report.json').chmod(0o644)
    (STAGE/'agenda.env').unlink()
    print(json.dumps(report))

try: install()
except Exception as ex:
    # No raw exception/connection strings or patient payloads in the console.
    print('Instalacao incompleta:',str(ex) if isinstance(ex,RuntimeError) else type(ex).__name__)
    raise SystemExit(1)
