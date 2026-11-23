"""Consistent SQLite/media backup and isolated restore. No credentials or network."""
import argparse
import contextlib
import datetime as dt
import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import sqlite3
import stat
import tempfile
import time

FORMAT = 'semdor-crm-backup-v1'
MARKER = 'recovery-required.json'
ID = re.compile(r'[a-f0-9]{32}')
CACHE = re.compile(r'[a-f0-9]{64}\.cache')
MEDIA = re.compile(r'media/[a-f0-9]{32}\.(bin|json)|media/[a-f0-9]{64}\.cache')
TABLES = {
    'conversations': ['id', 'sender', 'contact', 'data'],
    'incoming': ['sender', 'message_id'],
    'outgoing': ['id', 'conversation_id'],
    'workspace': ['kind', 'id', 'data'],
    'read_markers': ['actor', 'conversation_id', 'count'],
}
# As tabelas da auditoria nascem com o uso (a amostra, quality_picks, desde 26/10/2026).
OPTIONAL_TABLES = {'quality_reviews': ['conversation_id', 'subject_id', 'version', 'data'], 'quality_picks': ['conversation_id', 'subject_id', 'data'], 'history_inbox': ['id', 'received_at', 'body'], 'history_messages': ['sender', 'message_id', 'conversation_id'], 'history_media_pending': ['sender', 'message_id', 'data'], 'sqlite_sequence': ['name', 'seq']}


class BackupError(Exception):
    pass


def safe_path(value):
    path = Path(os.path.abspath(value))
    for part in [*reversed(path.parents), path]:
        if part.exists() or part.is_symlink():
            info = part.lstat()
            if stat.S_ISLNK(info.st_mode) or getattr(info, 'st_file_attributes', 0) & getattr(stat, 'FILE_ATTRIBUTE_REPARSE_POINT', 1024):
                raise BackupError('Links e pontos de redirecionamento não são permitidos.')
    return path


def regular(path):
    path = safe_path(path)
    if not path.is_file() or not stat.S_ISREG(path.stat().st_mode):
        raise BackupError('Arquivo necessário indisponível.')
    return path


def read_json(path, limit):
    with regular(path).open('rb') as file:
        raw = file.read(limit + 1)
    if len(raw) > limit:
        raise BackupError('Documento acima do limite permitido.')
    try:
        return json.loads(raw)
    except (ValueError, UnicodeError):
        raise BackupError('Documento inválido.') from None


def digest(path):
    value = hashlib.sha256()
    with regular(path).open('rb') as file:
        for block in iter(lambda: file.read(1024 * 1024), b''):
            value.update(block)
    return value.hexdigest()


def read_cache(path):
    with regular(path).open('rb') as file:
        raw = file.read(33)
    try:
        ident = raw.decode('ascii')
    except UnicodeError:
        raise BackupError('Identificador de cache inválido.') from None
    if not ID.fullmatch(ident):
        raise BackupError('Identificador de cache inválido.')
    return ident


def connection(path, immutable=False):
    uri = regular(path).as_uri() + '?mode=ro' + ('&immutable=1' if immutable else '')
    db = sqlite3.connect(uri, uri=True, timeout=5)
    db.execute('PRAGMA trusted_schema=OFF')
    return contextlib.closing(db)


def validate_database(path):
    with connection(path, True) as db:
        if db.execute('PRAGMA quick_check').fetchall() != [('ok',)]:
            raise BackupError('Integridade do banco não confirmada.')
        schema = db.execute("SELECT type,name,sql FROM sqlite_master WHERE type IN ('table','trigger','view')").fetchall()
        names = {name for kind, name, _ in schema if kind == 'table'}
        if not set(TABLES) <= names or not names <= set(TABLES) | set(OPTIONAL_TABLES) or any(kind != 'table' or 'VIRTUAL' in (sql or '').upper() for kind, _, sql in schema):
            raise BackupError('Esquema não compatível com esta versão do CRM.')
        for table, columns in (TABLES | {name: columns for name, columns in OPTIONAL_TABLES.items() if name in names}).items():
            if [row[1] for row in db.execute('PRAGMA table_info(' + table + ')')] != columns:
                raise BackupError('Colunas não compatíveis com esta versão do CRM.')
        for raw, in db.execute('SELECT data FROM workspace'):
            try:
                if not isinstance(json.loads(raw), dict):
                    raise ValueError()
            except (ValueError, TypeError):
                raise BackupError('Registro de configuração não compatível.') from None
        conversations = {}
        required = {}
        cache_keys = {}
        for ident, raw in db.execute('SELECT id,data FROM conversations'):
            try:
                value = json.loads(raw)
                if not isinstance(value, dict) or value.get('Id') != ident or not isinstance(value.get('Messages'), list):
                    raise ValueError()
                conversations[ident] = value
                for message in value['Messages']:
                    if not isinstance(message, dict):
                        raise ValueError()
                    attachment = message.get('AttachmentId')
                    if attachment:
                        if not isinstance(attachment, str) or not ID.fullmatch(attachment):
                            raise ValueError()
                        if attachment in required and required[attachment] != ident:
                            raise ValueError()
                        required[attachment] = ident
                    if message.get('Direction') == 'in':
                        message_id = message.get('Id')
                        if not isinstance(message_id, str):
                            raise ValueError()
                        key = hashlib.sha256((ident + ':' + message_id).encode()).hexdigest() + '.cache'
                        cache_keys[key] = ident
            except (ValueError, TypeError, KeyError):
                raise BackupError('Registro do banco não compatível.') from None
        return conversations, required, cache_keys


def copy_file(source, destination):
    source = regular(source)
    destination.parent.mkdir(parents=True, exist_ok=True)
    with source.open('rb') as src, destination.open('xb') as dst:
        shutil.copyfileobj(src, dst, 1024 * 1024)
    destination.chmod(0o600)


def attachment(path, ident, conversations):
    value = read_json(path, 65536)
    if not isinstance(value, dict) or value.get('Id') != ident or not isinstance(value.get('ConversationId'), str) or type(value.get('Size')) is not int or not 0 < value['Size'] <= 16 * 1024 * 1024:
        raise BackupError('Metadados de anexo inválidos.')
    if value['ConversationId'] not in conversations:
        return None
    return value


def validate_media(root, conversations, required, cache_keys):
    pairs = {}
    media = safe_path(root / 'media')
    if media.exists():
        for path in media.iterdir():
            regular(path)
            if re.fullmatch(r'[a-f0-9]{32}\.json', path.name):
                ident = path.stem
                value = attachment(path, ident, conversations)
                if value is None:
                    raise BackupError('Anexo não pertence ao banco da cópia.')
                binary = regular(media / (ident + '.bin'))
                if binary.stat().st_size != value['Size']:
                    raise BackupError('Tamanho do anexo não confere.')
                pairs[ident] = value
        for path in media.iterdir():
            if path.suffix == '.bin' and path.stem not in pairs:
                raise BackupError('Anexo sem metadados.')
            if CACHE.fullmatch(path.name):
                ident = read_cache(path)
                if path.name not in cache_keys or ident not in pairs or pairs[ident]['ConversationId'] != cache_keys[path.name]:
                    raise BackupError('Cache de mídia não confere.')
    if any(ident not in pairs or pairs[ident]['ConversationId'] != conversation for ident, conversation in required.items()):
        raise BackupError('Anexo referenciado não foi preservado.')
    return len(pairs)


def temporary_destination(destination, source):
    destination = safe_path(destination)
    source = safe_path(source)
    if destination.exists() or destination == source or destination.is_relative_to(source) or source.is_relative_to(destination):
        raise BackupError('Destino deve ser novo e separado da origem.')
    parent = safe_path(destination.parent)
    if not parent.is_dir():
        raise BackupError('Crie primeiro a pasta privada de destino.')
    temporary = Path(tempfile.mkdtemp(prefix='.crm-operation-', dir=parent))
    temporary.chmod(0o700)
    return destination, temporary


def cleanup(temporary):
    # Only a directory created by this process, directly inside the checked parent.
    checked = safe_path(temporary)
    if not checked.name.startswith('.crm-operation-'):
        raise BackupError('Diretório temporário inesperado.')
    shutil.rmtree(checked)


def create_backup(data_dir, destination, timeout=30):
    source = safe_path(data_dir)
    database = regular(source / 'crm.db')
    destination, temporary = temporary_destination(destination, source)
    try:
        started = time.monotonic()
        def progress(*_):
            if time.monotonic() - started > timeout:
                raise BackupError('Backup excedeu o prazo; nenhuma cópia foi publicada.')
        with connection(database) as db, contextlib.closing(sqlite3.connect(temporary / 'crm.db')) as saved:
            db.backup(saved, pages=128, progress=progress, sleep=0.05)
            saved.execute('PRAGMA journal_mode=DELETE')
        (temporary / 'crm.db').chmod(0o600)
        conversations, required, cache_keys = validate_database(temporary / 'crm.db')
        media = safe_path(source / 'media')
        copied = set()
        if media.exists():
            # Completed immutable pairs only; .webm conversions and orphan .bin are excluded.
            for path in sorted(media.iterdir()):
                safe_path(path)
                if not re.fullmatch(r'[a-f0-9]{32}\.json', path.name):
                    continue
                ident = path.stem
                value = attachment(path, ident, conversations)
                if value is None:
                    continue
                binary = regular(media / (ident + '.bin'))
                if binary.stat().st_size != value['Size']:
                    raise BackupError('Tamanho do anexo não confere.')
                copy_file(binary, temporary / 'media' / binary.name)
                copy_file(path, temporary / 'media' / path.name)
                copied.add(ident)
            for key in cache_keys:
                path = media / key
                if path.exists():
                    ident = read_cache(path)
                    if not ID.fullmatch(ident) or ident not in copied:
                        raise BackupError('Cache aponta para anexo não preservado; tente nova cópia.')
                    copy_file(path, temporary / 'media' / key)
        media_count = validate_media(temporary, conversations, required, cache_keys)
        entries = []
        for path in sorted(temporary.rglob('*')):
            if path.is_file():
                entries.append({'path': path.relative_to(temporary).as_posix(), 'size': path.stat().st_size, 'sha256': digest(path)})
        manifest = {'format': FORMAT, 'createdAt': dt.datetime.now(dt.timezone.utc).isoformat(),
                    'conversations': len(conversations), 'attachments': media_count, 'files': entries}
        (temporary / 'manifest.json').write_text(json.dumps(manifest, ensure_ascii=False, indent=2), encoding='utf-8')
        (temporary / 'manifest.json').chmod(0o600)
        verify_backup(temporary)
        temporary.rename(destination)
        return {'operation': 'backup', 'integrity': 'ok', 'conversations': len(conversations), 'attachments': media_count, 'files': len(entries)}
    finally:
        if temporary.exists():
            cleanup(temporary)


def verify_backup(folder):
    root = safe_path(folder)
    manifest = read_json(root / 'manifest.json', 4 * 1024 * 1024)
    if not isinstance(manifest, dict) or manifest.get('format') != FORMAT or not isinstance(manifest.get('files'), list) or not 1 <= len(manifest['files']) <= 20000:
        raise BackupError('Manifesto não compatível.')
    names = set()
    for entry in manifest['files']:
        if not isinstance(entry, dict):
            raise BackupError('Entrada de arquivo inválida.')
        name = entry.get('path')
        if not isinstance(name, str) or name != 'crm.db' and not MEDIA.fullmatch(name) or name in names:
            raise BackupError('Caminho de arquivo não permitido.')
        names.add(name)
        if type(entry.get('size')) is not int or entry['size'] < 0 or not isinstance(entry.get('sha256'), str) or not re.fullmatch(r'[a-f0-9]{64}', entry['sha256']):
            raise BackupError('Tamanho ou hash inválido.')
        path = regular(root / name)
        if path.stat().st_size != entry['size'] or digest(path) != entry['sha256']:
            raise BackupError('Arquivo diverge do manifesto.')
    actual = set()
    for path in root.rglob('*'):
        safe_path(path)
        if path.is_file():
            actual.add(path.relative_to(root).as_posix())
        elif path != root / 'media':
            raise BackupError('Diretório adicional não permitido.')
    if 'crm.db' not in names or actual != names | {'manifest.json'}:
        raise BackupError('Há arquivo ausente ou adicional na cópia.')
    conversations, required, cache_keys = validate_database(root / 'crm.db')
    media_count = validate_media(root, conversations, required, cache_keys)
    if manifest.get('conversations') != len(conversations) or manifest.get('attachments') != media_count:
        raise BackupError('Contagens não conferem com o banco.')
    return manifest


def quarantine(database):
    counts = {'messagesUncertain': 0, 'jobsBlocked': 0, 'aiJobsSkipped': 0, 'sessionsRevoked': 0}
    now = dt.datetime.now(dt.timezone.utc).isoformat()
    with contextlib.closing(sqlite3.connect(database)) as db:
        db.execute('PRAGMA trusted_schema=OFF')
        with db:
            # A backup predates subsequent logouts. Restoring it must not revive
            # old authentication cookies or connected-browser leases.
            counts['sessionsRevoked'] = db.execute("DELETE FROM workspace WHERE kind='reception-session'").rowcount
            for ident, raw in db.execute('SELECT id,data FROM conversations').fetchall():
                value = json.loads(raw)
                for message in value['Messages']:
                    if message.get('Direction') == 'out' and message.get('Status') == 'sending':
                        message['Status'] = 'uncertain'
                        message['Error'] = 'Cópia restaurada; confira o resultado no provedor antes de reenviar.'
                        counts['messagesUncertain'] += 1
                value['Menu'] = None
                if not value.get('Closed') and value.get('AgentId') is None:
                    value['AttendanceMode'] = 'waiting-human'
                    value['HandoffReason'] = 'Cópia restaurada; atendimento requer conciliação'
                value['Version'] = value.get('Version', 0) + 1
                value['UpdatedAt'] = now
                value.setdefault('Audit', []).append({'At': now, 'Actor': 'Recuperação do CRM', 'Action': 'Restaurou cópia isolada; automações suspensas até conciliação'})
                db.execute('UPDATE conversations SET data=? WHERE id=?', (json.dumps(value, ensure_ascii=False), ident))
            for kind, ident, raw in db.execute('SELECT kind,id,data FROM workspace').fetchall():
                value = json.loads(raw)
                changed = False
                if kind == 'flowjob' and value.get('State') in ['queued', 'processing']:
                    value['State'] = 'uncertain' if value['State'] == 'processing' else 'blocked'
                    value['Description'] = 'Cópia restaurada; concilie esta ação antes de qualquer repetição.'
                    counts['jobsBlocked'] += 1
                    changed = True
                elif kind == 'ai-job' and value.get('State') in ['queued', 'processing']:
                    value['State'] = 'skipped'
                    counts['aiJobsSkipped'] += 1
                    changed = True
                elif (kind, ident) in [('flow', 'main'), ('recall', 'config'), ('ai-config', 'main')]:
                    if kind == 'flow':
                        value.update(MenuEnabled=False, RemindersEnabled=False)
                    elif kind == 'ai-config':
                        value.update(Enabled=False, Mode='observer')
                    else:
                        value['Enabled'] = False
                    value['Version'] = value.get('Version', 0) + 1
                    value['UpdatedAt'] = now
                    changed = True
                if changed:
                    db.execute('UPDATE workspace SET data=? WHERE kind=? AND id=?', (json.dumps(value, ensure_ascii=False), kind, ident))
            if db.execute("SELECT 1 FROM workspace WHERE kind='ai-config' AND id='main'").fetchone() is None:
                value = {'Id': 'main', 'AssistantName': 'Jade', 'Mode': 'observer', 'Enabled': False, 'Version': 1, 'UpdatedAt': now}
                db.execute("INSERT INTO workspace VALUES('ai-config','main',?)", (json.dumps(value),))
        db.execute('PRAGMA journal_mode=DELETE')
    return counts


def restore_backup(folder, destination):
    source = safe_path(folder)
    manifest = verify_backup(source)
    destination, temporary = temporary_destination(destination, source)
    try:
        for entry in manifest['files']:
            path = temporary / entry['path']
            copy_file(source / entry['path'], path)
            if path.stat().st_size != entry['size'] or digest(path) != entry['sha256']:
                raise BackupError('Arquivo mudou durante a restauração.')
        conversations, required, cache_keys = validate_database(temporary / 'crm.db')
        validate_media(temporary, conversations, required, cache_keys)
        counts = quarantine(temporary / 'crm.db')
        validate_database(temporary / 'crm.db')
        marker = {'format': FORMAT, 'restoredAt': dt.datetime.now(dt.timezone.utc).isoformat(),
                  'sourceManifestSha256': digest(source / 'manifest.json'), 'requiresReconciliation': True, **counts}
        (temporary / MARKER).write_text(json.dumps(marker, ensure_ascii=False, indent=2), encoding='utf-8')
        (temporary / MARKER).chmod(0o600)
        temporary.rename(destination)
        return {'operation': 'restore', 'integrity': 'ok', 'requiresReconciliation': True,
                'conversations': len(conversations), 'attachments': manifest['attachments'], **counts}
    finally:
        if temporary.exists():
            cleanup(temporary)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest='command', required=True)
    create = commands.add_parser('create')
    create.add_argument('--data-dir', required=True)
    create.add_argument('--destination', required=True)
    verify = commands.add_parser('verify')
    verify.add_argument('--backup', required=True)
    restore = commands.add_parser('restore')
    restore.add_argument('--backup', required=True)
    restore.add_argument('--destination', required=True)
    args = parser.parse_args()
    try:
        if args.command == 'create':
            result = create_backup(args.data_dir, args.destination)
        elif args.command == 'restore':
            result = restore_backup(args.backup, args.destination)
        else:
            manifest = verify_backup(args.backup)
            result = {'operation': 'verify', 'integrity': 'ok', 'conversations': manifest['conversations'], 'attachments': manifest['attachments']}
        print(json.dumps(result, ensure_ascii=False))
    except (BackupError, OSError, sqlite3.Error, ValueError, TypeError, KeyError):
        # Do not put private paths, records or data from errors in the terminal.
        print(json.dumps({'operation': args.command, 'integrity': 'failed', 'message': 'Operação não concluída. Confira integridade, anexos, caminhos e permissões; nenhum destino existente é substituído.'}, ensure_ascii=False))
        raise SystemExit(1) from None


if __name__ == '__main__':
    main()
