import contextlib
import hashlib
import importlib.util
import json
import os
from pathlib import Path
import sqlite3
import subprocess
import tempfile
import threading
import time
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('crm_backup', Path(__file__).resolve().parents[1] / 'tools/crm-backup.py')
backup = importlib.util.module_from_spec(spec)
spec.loader.exec_module(backup)


class BackupTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix='crm-backup-test-')
        self.root = Path(self.temp.name)
        self.data = self.root / 'data'
        self.data.mkdir()
        self.copy = self.root / 'copy'
        self.restore = self.root / 'restored'
        self.db = self.data / 'crm.db'
        self.ident = 'a' * 32
        self.file_id = 'b' * 32
        with contextlib.closing(sqlite3.connect(self.db)) as db:
            db.executescript('''
                PRAGMA journal_mode=WAL;
                CREATE TABLE conversations(id TEXT PRIMARY KEY,sender TEXT NOT NULL,contact TEXT NOT NULL,data TEXT NOT NULL,UNIQUE(sender,contact));
                CREATE TABLE incoming(sender TEXT NOT NULL,message_id TEXT NOT NULL,PRIMARY KEY(sender,message_id));
                CREATE TABLE outgoing(id TEXT PRIMARY KEY,conversation_id TEXT NOT NULL);
                CREATE TABLE workspace(kind TEXT NOT NULL,id TEXT NOT NULL,data TEXT NOT NULL,PRIMARY KEY(kind,id));
                CREATE TABLE read_markers(actor TEXT NOT NULL,conversation_id TEXT NOT NULL,count INTEGER NOT NULL,PRIMARY KEY(actor,conversation_id));
            ''')
            value = {'Id': self.ident, 'Messages': [{'Id': 'incoming', 'Direction': 'in', 'Text': 'Pergunta fictícia'},
                {'Id': 'reply', 'Direction': 'out', 'Status': 'sending', 'AttachmentId': self.file_id, 'Text': 'Resposta fictícia'}],
                'Version': 3, 'AgentId': None, 'AttendanceMode': 'ai', 'Menu': {'JobId': 'job'}, 'Audit': [], 'Closed': False}
            db.execute('INSERT INTO conversations VALUES(?,?,?,?)', (self.ident, 'sender', 'contact', json.dumps(value)))
            rows = [
                ('flowjob', 'processing', {'Kind': 'menu', 'State': 'processing'}),
                ('flowjob', 'queued', {'Kind': 'decision', 'State': 'queued'}),
                ('flowjob', 'delivered', {'Kind': 'reminder', 'State': 'delivered'}),
                ('ai-job', 'queued', {'State': 'queued'}),
                ('ai-config', 'main', {'Enabled': True, 'Mode': 'automatic', 'Version': 3}),
                ('flow', 'main', {'MenuEnabled': True, 'RemindersEnabled': True, 'Version': 2}),
                ('recall', 'config', {'Enabled': True, 'Version': 1}),
                ('ai-learning', 'candidate', {'Status': 'pending', 'Occurrences': 2, 'ConversationId': self.ident, 'QuestionMessageId': 'incoming', 'AnswerMessageId': 'reply'}),
                ('ai-learning-capture', 'receipt', {'CandidateId': 'candidate'}),
            ]
            db.executemany('INSERT INTO workspace VALUES(?,?,?)', [(kind, ident, json.dumps(value)) for kind, ident, value in rows])
            db.execute('INSERT INTO outgoing VALUES(?,?)', ('reply', self.ident))
            db.execute('INSERT INTO incoming VALUES(?,?)', ('sender', 'incoming'))
            db.execute('INSERT INTO read_markers VALUES(?,?,?)', ('ana', self.ident, 1))
            db.commit()
        media = self.data / 'media'
        media.mkdir()
        raw = b'%PDF-1.4\nSynthetic backup document'
        (media / (self.file_id + '.bin')).write_bytes(raw)
        metadata = {'Id': self.file_id, 'ConversationId': self.ident, 'Actor': 'ana', 'Name': 'exemplo.pdf', 'Mime': 'application/pdf', 'Type': 'DOCUMENT', 'Size': len(raw)}
        (media / (self.file_id + '.json')).write_text(json.dumps(metadata), encoding='utf-8')
        self.key = hashlib.sha256((self.ident + ':incoming').encode()).hexdigest() + '.cache'
        (media / self.key).write_text(self.file_id, encoding='ascii')

    def tearDown(self):
        self.temp.cleanup()

    def rows(self, database):
        with contextlib.closing(sqlite3.connect(database)) as db:
            return {(kind, ident): json.loads(raw) for kind, ident, raw in db.execute('SELECT kind,id,data FROM workspace')}

    def test_restore_revokes_old_login_sessions_without_discarding_learning(self):
        with contextlib.closing(sqlite3.connect(self.db)) as db:
            db.execute("INSERT INTO workspace VALUES('reception-session',?,?)", ('c' * 32, json.dumps({
                'Id': 'c' * 32, 'Actor': 'ana', 'ExpiresAt': '2099-01-01T00:00:00Z', 'SeenAt': '2098-12-31T23:59:59Z'})))
            db.commit()
        before = self.rows(self.db)
        backup.create_backup(self.data, self.copy)
        self.assertEqual(before, self.rows(self.copy / 'crm.db'))
        result = backup.restore_backup(self.copy, self.restore)
        self.assertEqual(1, result['sessionsRevoked'])
        rows = self.rows(self.restore / 'crm.db')
        self.assertFalse(any(kind == 'reception-session' for kind, ident in rows))
        self.assertEqual(before[('ai-learning', 'candidate')], rows[('ai-learning', 'candidate')])
        self.assertEqual(before[('ai-learning-capture', 'receipt')], rows[('ai-learning-capture', 'receipt')])

    def test_roundtrip_preserves_messages_learning_receipts_and_media_but_quarantines_automation(self):
        before = self.rows(self.db)
        result = backup.create_backup(self.data, self.copy)
        self.assertEqual('ok', result['integrity'])
        self.assertEqual(1, result['attachments'])
        self.assertEqual(before, self.rows(self.copy / 'crm.db'))
        restored = backup.restore_backup(self.copy, self.restore)
        self.assertEqual({'messagesUncertain': 1, 'jobsBlocked': 2, 'aiJobsSkipped': 1}, {k: restored[k] for k in ['messagesUncertain', 'jobsBlocked', 'aiJobsSkipped']})
        rows = self.rows(self.restore / 'crm.db')
        self.assertEqual('uncertain', rows[('flowjob', 'processing')]['State'])
        self.assertEqual('blocked', rows[('flowjob', 'queued')]['State'])
        self.assertEqual('delivered', rows[('flowjob', 'delivered')]['State'])
        self.assertEqual('skipped', rows[('ai-job', 'queued')]['State'])
        self.assertEqual('observer', rows[('ai-config', 'main')]['Mode'])
        self.assertFalse(rows[('flow', 'main')]['MenuEnabled'])
        self.assertFalse(rows[('flow', 'main')]['RemindersEnabled'])
        self.assertFalse(rows[('recall', 'config')]['Enabled'])
        for kind in ['ai-learning', 'ai-learning-capture']:
            key = next(key for key in before if key[0] == kind)
            self.assertEqual(before[key], rows[key])
        self.assertTrue((self.restore / backup.MARKER).is_file())
        self.assertEqual((self.data / 'media' / (self.file_id + '.bin')).read_bytes(), (self.restore / 'media' / (self.file_id + '.bin')).read_bytes())
        self.assertEqual(self.file_id, (self.restore / 'media' / self.key).read_text())
        with contextlib.closing(sqlite3.connect(self.restore / 'crm.db')) as db:
            conversation = json.loads(db.execute('SELECT data FROM conversations').fetchone()[0])
            self.assertEqual('uncertain', conversation['Messages'][1]['Status'])
            self.assertEqual('waiting-human', conversation['AttendanceMode'])
            self.assertIsNone(conversation['Menu'])
            self.assertEqual(4, conversation['Version'])
            self.assertEqual(1, db.execute('SELECT COUNT(*) FROM incoming').fetchone()[0])
            self.assertEqual(1, db.execute('SELECT COUNT(*) FROM outgoing').fetchone()[0])
            self.assertEqual(1, db.execute('SELECT count FROM read_markers').fetchone()[0])
        self.assertEqual(before, self.rows(self.db))

    def test_live_wal_includes_committed_rows_and_excludes_uncommitted_rows(self):
        with contextlib.closing(sqlite3.connect(self.db)) as writer:
            writer.execute("INSERT INTO workspace VALUES('task','committed','{}')")
            writer.commit()
            writer.execute("INSERT INTO workspace VALUES('task','uncommitted','{}')")
            backup.create_backup(self.data, self.copy)
            writer.rollback()
        rows = self.rows(self.copy / 'crm.db')
        self.assertIn(('task', 'committed'), rows)
        self.assertNotIn(('task', 'uncommitted'), rows)
        self.assertFalse((self.copy / 'crm.db-wal').exists())

    def test_online_writes_continue_during_backup(self):
        stop = threading.Event()
        wrote = threading.Event()
        errors = []
        def write():
            try:
                with contextlib.closing(sqlite3.connect(self.db, timeout=5)) as db:
                    n = 0
                    while not stop.is_set():
                        db.execute('INSERT INTO workspace VALUES(?,?,?)', ('task', 'live-' + str(n), '{}'))
                        db.commit()
                        wrote.set()
                        n += 1
                        time.sleep(0.002)
            except Exception as error:
                errors.append(error)
        thread = threading.Thread(target=write)
        thread.start()
        try:
            self.assertTrue(wrote.wait(5))
            backup.create_backup(self.data, self.copy)
            backup.verify_backup(self.copy)
        finally:
            stop.set()
            thread.join(5)
        self.assertFalse(thread.is_alive())
        self.assertFalse(errors)

    def test_secrets_converters_orphan_files_and_future_cache_are_excluded(self):
        (self.data / 'credentials.env').write_text('FAKE_KEY=do-not-copy')
        media = self.data / 'media'
        (media / 'private.env').write_text('FAKE_KEY=do-not-copy')
        (media / ('c' * 32 + '.webm')).write_bytes(b'conversion')
        (media / ('d' * 32 + '.bin')).write_bytes(b'partial')
        (media / ('e' * 64 + '.cache')).write_text(self.file_id)
        backup.create_backup(self.data, self.copy)
        names = {entry['path'] for entry in backup.verify_backup(self.copy)['files']}
        self.assertEqual({'crm.db', 'media/' + self.file_id + '.bin', 'media/' + self.file_id + '.json', 'media/' + self.key}, names)

    def test_missing_referenced_media_fails_without_publishing_a_partial_copy(self):
        (self.data / 'media' / (self.file_id + '.bin')).unlink()
        with self.assertRaises(backup.BackupError):
            backup.create_backup(self.data, self.copy)
        self.assertFalse(self.copy.exists())
        self.assertFalse(list(self.root.glob('.crm-operation-*')))

    def test_metadata_size_mismatch_fails(self):
        (self.data / 'media' / (self.file_id + '.bin')).write_bytes(b'changed')
        with self.assertRaises(backup.BackupError):
            backup.create_backup(self.data, self.copy)

    def test_cache_cannot_refer_to_another_conversation(self):
        (self.data / 'media' / self.key).write_text('c' * 32)
        with self.assertRaises(backup.BackupError):
            backup.create_backup(self.data, self.copy)

    def test_existing_destination_is_never_overwritten(self):
        self.copy.mkdir()
        (self.copy / 'keep.txt').write_text('unchanged')
        with self.assertRaises(backup.BackupError):
            backup.create_backup(self.data, self.copy)
        self.assertEqual('unchanged', (self.copy / 'keep.txt').read_text())
        backup.create_backup(self.data, self.root / 'backup')
        with self.assertRaises(backup.BackupError):
            backup.restore_backup(self.root / 'backup', self.data)

    def test_destination_inside_source_is_rejected(self):
        with self.assertRaises(backup.BackupError):
            backup.create_backup(self.data, self.data / 'nested')
        self.assertFalse((self.data / 'nested').exists())

    def test_file_corruption_is_detected_before_restoring(self):
        backup.create_backup(self.data, self.copy)
        path = self.copy / 'media' / (self.file_id + '.bin')
        raw = path.read_bytes()
        path.write_bytes(b'X' + raw[1:])
        with self.assertRaises(backup.BackupError):
            backup.restore_backup(self.copy, self.restore)
        self.assertFalse(self.restore.exists())

    def test_manifest_rejects_traversal_absolute_duplicate_and_backslash_paths(self):
        backup.create_backup(self.data, self.copy)
        path = self.copy / 'manifest.json'
        original = path.read_text()
        for name in ['../outside.env', 'C:/outside.env', '/outside.env', 'media\\outside.bin', 'crm.db']:
            with self.subTest(name=name):
                value = json.loads(original)
                value['files'].append({'path': name, 'size': 0, 'sha256': '0' * 64})
                path.write_text(json.dumps(value))
                with self.assertRaises(backup.BackupError):
                    backup.restore_backup(self.copy, self.restore)
                self.assertFalse(self.restore.exists())
        path.write_text(original)

    def test_extra_file_and_missing_file_are_rejected(self):
        backup.create_backup(self.data, self.copy)
        extra = self.copy / 'secret.env'
        extra.write_text('fake')
        with self.assertRaises(backup.BackupError):
            backup.verify_backup(self.copy)
        extra.unlink()
        (self.copy / 'media' / (self.file_id + '.bin')).unlink()
        with self.assertRaises(backup.BackupError):
            backup.verify_backup(self.copy)

    def test_symlink_source_and_manifest_file_are_rejected(self):
        linked = self.root / 'linked'
        try:
            linked.symlink_to(self.data, target_is_directory=True)
        except OSError:
            self.skipTest('Sistema não permite criar link neste usuário.')
        with self.assertRaises(backup.BackupError):
            backup.create_backup(linked, self.copy)
        backup.create_backup(self.data, self.copy)
        path = self.copy / 'media' / (self.file_id + '.bin')
        path.unlink()
        path.symlink_to(self.data / 'media' / (self.file_id + '.bin'))
        with self.assertRaises(backup.BackupError):
            backup.verify_backup(self.copy)

    def test_changed_file_during_restore_is_not_published(self):
        backup.create_backup(self.data, self.copy)
        original = backup.copy_file
        def changed(source, destination):
            original(source, destination)
            if destination.suffix == '.bin':
                destination.write_bytes(b'changed')
        with patch.object(backup, 'copy_file', changed), self.assertRaises(backup.BackupError):
            backup.restore_backup(self.copy, self.restore)
        self.assertFalse(self.restore.exists())
        self.assertFalse(list(self.root.glob('.crm-operation-*')))

    @unittest.skipUnless(os.name == 'nt', 'Ensaio específico de ponto de junção do Windows.')
    def test_windows_junction_is_rejected_for_source_and_media_without_following_it(self):
        def junction(path, target):
            env = dict(os.environ, CRM_TEST_LINK=str(path), CRM_TEST_TARGET=str(target))
            subprocess.run(['powershell.exe', '-NoProfile', '-NonInteractive', '-Command',
                'New-Item -ItemType Junction -Path $env:CRM_TEST_LINK -Target $env:CRM_TEST_TARGET -ErrorAction Stop | Out-Null'],
                env=env, check=True, capture_output=True, timeout=15)
        linked = self.root / 'junction'
        junction(linked, self.data)
        try:
            with self.assertRaises(backup.BackupError):
                backup.create_backup(linked, self.copy)
        finally:
            self.assertTrue(linked.absolute().is_relative_to(self.root.absolute()))
            linked.rmdir()
        backup.create_backup(self.data, self.copy)
        media = self.copy / 'media'
        media.rename(self.root / 'stashed-media')
        junction(media, self.data / 'media')
        try:
            with self.assertRaises(backup.BackupError):
                backup.verify_backup(self.copy)
        finally:
            self.assertTrue(media.absolute().is_relative_to(self.root.absolute()))
            media.rmdir()
        self.assertTrue((self.data / 'media' / (self.file_id + '.bin')).exists())

    def test_missing_configuration_restores_as_observer(self):
        with contextlib.closing(sqlite3.connect(self.db)) as db:
            db.execute("DELETE FROM workspace WHERE kind='ai-config'")
            db.commit()
        backup.create_backup(self.data, self.copy)
        backup.restore_backup(self.copy, self.restore)
        self.assertEqual('observer', self.rows(self.restore / 'crm.db')[('ai-config', 'main')]['Mode'])

    def test_quality_review_history_is_preserved_when_its_optional_table_exists(self):
        with contextlib.closing(sqlite3.connect(self.db)) as db:
            db.execute('CREATE TABLE quality_reviews(conversation_id TEXT NOT NULL,subject_id TEXT NOT NULL,version INTEGER NOT NULL,data TEXT NOT NULL,PRIMARY KEY(conversation_id,subject_id,version))')
            db.execute('INSERT INTO quality_reviews VALUES(?,?,?,?)', (self.ident, 'ana', 3, '{"review":"fictitious"}'))
            db.commit()
        backup.create_backup(self.data, self.copy)
        backup.restore_backup(self.copy, self.restore)
        with contextlib.closing(sqlite3.connect(self.restore / 'crm.db')) as db:
            self.assertEqual((self.ident, 'ana', 3, '{"review":"fictitious"}'), db.execute('SELECT * FROM quality_reviews').fetchone())

    def test_audit_sample_table_is_accepted_and_preserved(self):
        # 26/10/2026: a amostra da auditoria (quality_picks) nasce com o uso; o backup não pode recusá-la.
        with contextlib.closing(sqlite3.connect(self.db)) as db:
            db.execute('CREATE TABLE quality_picks(conversation_id TEXT NOT NULL,subject_id TEXT NOT NULL,data TEXT NOT NULL,PRIMARY KEY(conversation_id,subject_id))')
            db.execute('INSERT INTO quality_picks VALUES(?,?,?)', (self.ident, 'ana', '{"Reason":"fictitious"}'))
            db.commit()
        backup.create_backup(self.data, self.copy)
        backup.restore_backup(self.copy, self.restore)
        with contextlib.closing(sqlite3.connect(self.restore / 'crm.db')) as db:
            self.assertEqual((self.ident, 'ana', '{"Reason":"fictitious"}'), db.execute('SELECT * FROM quality_picks').fetchone())

    def test_unknown_schema_and_non_object_workspace_records_are_rejected(self):
        with contextlib.closing(sqlite3.connect(self.db)) as db:
            db.execute("INSERT INTO workspace VALUES('task','invalid','null')")
            db.commit()
        with self.assertRaises(backup.BackupError):
            backup.create_backup(self.data, self.copy)
        with contextlib.closing(sqlite3.connect(self.db)) as db:
            db.execute("DELETE FROM workspace WHERE id='invalid'")
            db.execute('CREATE TABLE unknown(id TEXT)')
            db.commit()
        with self.assertRaises(backup.BackupError):
            backup.create_backup(self.data, self.copy)

    def test_deadline_discards_the_partial_database(self):
        with self.assertRaises(backup.BackupError):
            backup.create_backup(self.data, self.copy, timeout=-1)
        self.assertFalse(self.copy.exists())
        self.assertFalse(list(self.root.glob('.crm-operation-*')))


if __name__ == '__main__':
    unittest.main()
