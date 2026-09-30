import contextlib
import hashlib
import importlib.util
import json
from pathlib import Path
import sqlite3
import tempfile
import unittest
from unittest.mock import patch

spec = importlib.util.spec_from_file_location('crm_release_tests', Path(__file__).resolve().parents[1] / 'tools/crm-release.py')
release = importlib.util.module_from_spec(spec); spec.loader.exec_module(release)

class ReleaseTests(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory(prefix='crm-release-test-'); self.root = Path(self.temp.name)
        self.published = self.root / 'published'; self.published.mkdir(); (self.published / 'wwwroot').mkdir()
        for name in ['Clinica.Crm.dll', 'Clinica.Crm.deps.json', 'wwwroot/index.html', 'wwwroot/app.js', 'wwwroot/style.css']:
            (self.published / name).write_bytes(b'synthetic release asset')
        (self.published / 'appsettings.json').write_text(json.dumps({'AllowedHosts':'*', 'Logging':{'LogLevel':{'Default':'Warning'}}}))
        (self.published / 'Clinica.Crm.runtimeconfig.json').write_text(json.dumps({'runtimeOptions':{'tfm':'net8.0','frameworks':[{'name':'Microsoft.NETCore.App','version':'8.0.0'},{'name':'Microsoft.AspNetCore.App','version':'8.0.0'}]}}))
        self.package = self.root / 'package'; self.install = self.root / 'installation'
        self.data = self.root / 'private-data'; self.data.mkdir()
        self.keys = self.root / 'private-keys'; self.keys.mkdir()
        self.config = self.root / 'private.env'; self.accounts = self.root / 'accounts.json'; self.accounts.write_text('[]')
        self.config.write_text('\n'.join(['CRM_PROFILE=production','CRM_DEMO=false','ASPNETCORE_ENVIRONMENT=Production','CRM_SEND_ENABLED=false','ASPNETCORE_URLS=http://127.0.0.1:5192', f'CRM_DATA_DIR={self.data}', f'CRM_KEYS_DIR={self.keys}', f'CRM_AGENTS_FILE={self.accounts}']))
        self.ident = 'a' * 32
        with contextlib.closing(sqlite3.connect(self.data / 'crm.db', isolation_level=None)) as db:
            for name, cols in release.backup.TABLES.items(): db.execute('CREATE TABLE '+name+'('+','.join(c+' TEXT' for c in cols)+')')
            db.execute('INSERT INTO conversations VALUES(?,?,?,?)', (self.ident,'sender','fictional',json.dumps({'Id':self.ident,'Messages':[]})))
            for kind, ident, value in [('ai-config','main',{'Mode':'observer'}), ('ai-learning','suggestion',{'Status':'pending','Occurrences':2}), ('ai-learning-capture','receipt',{'CandidateId':'suggestion'})]:
                db.execute('INSERT INTO workspace VALUES(?,?,?)',(kind,ident,json.dumps(value)))
        self.holder = patch.object(release,'data_lease', self.fake_lease); self.holder.start()
    def tearDown(self):
        self.holder.stop()
        checked=release.backup.safe_path(self.root).resolve()
        if checked.parent != Path(tempfile.gettempdir()).resolve() or not checked.name.startswith('crm-release-test-'): raise RuntimeError('Unexpected fixture directory')
        self.temp.cleanup()
    @contextlib.contextmanager
    def fake_lease(self,*_):
        class Guard:
            def poll(self): return None
        yield Guard()
    def staged(self, commit='a'*40, destination=None):
        destination = destination or self.package
        result = release.pack(self.published,destination,commit)
        release.stage(destination,self.install,result['manifestSha256'])
        return result
    def select(self, ident, name='backup', **kwargs):
        return release.select(self.install,ident,self.config,self.root/name,'unused-fake-runtime',**kwargs)
    def test_package_verifies_exact_bytes_and_stages_without_private_files(self):
        result = self.staged(); manifest = release.verify(self.package,result['manifestSha256'])
        self.assertEqual(result['releaseId'],manifest['releaseId']); self.assertNotIn('private', (self.package/'release.json').read_text())
        self.assertTrue((self.install/'releases'/result['releaseId']/'app/Clinica.Crm.dll').is_file())
        self.assertFalse((self.install/'state.json').exists())
    def test_private_or_unknown_publish_files_are_refused(self):
        for name in ['password.env','accounts.json','crm.db','appsettings.Production.json','patient.txt','Clinica.Crm.exe']:
            with self.subTest(name=name):
                path=self.published/name; path.write_text('CANARY-PRIVATE')
                with self.assertRaises(release.ReleaseError): release.pack(self.published,self.package,'a'*40)
                path.unlink(); self.assertFalse(self.package.exists())
    def test_secrets_in_appsettings_are_not_packaged(self):
        path=self.published/'appsettings.json'; path.write_text(json.dumps({'AllowedHosts':'*','INFOBIP_API_KEY':'CANARY-PRIVATE'}))
        with self.assertRaises(release.ReleaseError): release.pack(self.published,self.package,'a'*40)
        self.assertFalse(self.package.exists())
    def test_integrity_rejects_tampering_missing_and_extra_files(self):
        self.staged(); path=self.package/'app/wwwroot/app.js'; original=path.read_bytes()
        path.write_bytes(b'changed')
        with self.assertRaises(release.ReleaseError): release.verify(self.package)
        path.unlink()
        with self.assertRaises(release.ReleaseError): release.verify(self.package)
        path.write_bytes(original); extra=self.package/'app/wwwroot/extra.js'; extra.write_bytes(b'extra')
        with self.assertRaises(release.ReleaseError): release.verify(self.package)
    def test_manifest_pin_and_identity_are_required_before_staging(self):
        result=release.pack(self.published,self.package,'a'*40)
        with self.assertRaises(release.ReleaseError): release.stage(self.package,self.install,'0'*64)
        self.assertFalse(self.install.exists())
        manifest=json.loads((self.package/'release.json').read_text()); manifest['commit']='b'*40
        (self.package/'release.json').write_text(json.dumps(manifest))
        with self.assertRaises(release.ReleaseError): release.verify(self.package)
    def test_paths_with_traversal_colon_device_or_windows_case_collision_are_rejected(self):
        for name in ['../x.dll','/x.dll','app.js:secret','wwwroot/../x.js','wwwroot/CON.js','wwwroot/x./file.js','wwwroot//x.js']:
            self.assertFalse(release.allowed(name),name)
        self.staged(); manifest=json.loads((self.package/'release.json').read_text())
        duplicate=dict(next(x for x in manifest['files'] if x['path']=='wwwroot/style.css'),path='wwwroot/STYLE.css')
        manifest['files'].append(duplicate)
        payload={key:manifest[key] for key in ('format','schema','commit','files')}
        manifest['releaseId']=manifest['commit'][:12]+'-'+release.digest_value(payload)[:12]
        (self.package/'release.json').write_bytes(release.canonical(manifest))
        with self.assertRaises(release.ReleaseError): release.verify(self.package)
    def test_existing_package_and_release_are_not_overwritten(self):
        result=self.staged(); before=(self.package/'release.json').read_bytes()
        with self.assertRaises(release.backup.BackupError): release.pack(self.published,self.package,'b'*40)
        with self.assertRaises(release.backup.BackupError): release.stage(self.package,self.install,result['manifestSha256'])
        self.assertEqual(before,(self.package/'release.json').read_bytes())
    def test_active_controller_prevents_switch_and_stage(self):
        result=self.staged()
        with release.lease(self.install):
            with self.assertRaises(release.ReleaseError): self.select(result['releaseId'])
            with self.assertRaises(release.ReleaseError): release.stage(self.package,self.install,result['manifestSha256'])
        self.assertFalse((self.install/'state.json').exists())
    def test_rollback_changes_code_only_and_preserves_newer_learning_and_messages(self):
        first=self.staged(); self.select(first['releaseId'])
        (self.published/'wwwroot/app.js').write_bytes(b'synthetic next release')
        second=self.staged('b'*40,self.root/'package-b'); self.select(second['releaseId'],'backup-b')
        with contextlib.closing(sqlite3.connect(self.data/'crm.db', isolation_level=None)) as db: db.execute('INSERT INTO incoming VALUES(?,?)',('sender','new-message-after-update'))
        before=(self.data/'crm.db').read_bytes()
        result=self.select(None,'backup-rollback',rollback=True)
        self.assertEqual(first['releaseId'],result['current']); self.assertFalse(result['dataRestored'])
        self.assertEqual(before,(self.data/'crm.db').read_bytes())
        with contextlib.closing(sqlite3.connect(self.data/'crm.db', isolation_level=None)) as db:
            self.assertEqual(1,db.execute('SELECT COUNT(*) FROM incoming').fetchone()[0]); self.assertEqual(2,db.execute("SELECT COUNT(*) FROM workspace WHERE kind LIKE 'ai-learning%'").fetchone()[0])
    def test_changed_persistent_paths_or_config_inside_release_are_refused(self):
        result=self.staged(); self.select(result['releaseId'])
        self.config.write_text(self.config.read_text().replace(str(self.keys),str(self.root/'other-keys')))
        with self.assertRaises(release.ReleaseError): self.select(result['releaseId'],'backup-b')
        inside=self.install/'private.env'; inside.write_text(self.config.read_text())
        with self.assertRaises(release.ReleaseError): release.configuration(inside,self.install)
    def test_backup_or_preflight_failure_never_changes_selected_version(self):
        first=self.staged(); self.select(first['releaseId']); before=(self.install/'state.json').read_bytes()
        second=self.staged('b'*40,self.root/'package-b')
        with patch.object(release.backup,'create_backup',side_effect=release.backup.BackupError('failed')):
            with self.assertRaises(release.backup.BackupError): self.select(second['releaseId'],'failed-backup')
        with patch.object(release,'data_lease',side_effect=release.ReleaseError('failed')):
            with self.assertRaises(release.ReleaseError): self.select(second['releaseId'],'failed-guard')
        self.assertEqual(before,(self.install/'state.json').read_bytes())
    def test_lost_database_lease_does_not_commit_a_switch(self):
        first=self.staged(); self.select(first['releaseId']); before=(self.install/'state.json').read_bytes()
        second=self.staged('b'*40,self.root/'package-b')
        @contextlib.contextmanager
        def lost(*_):
            class Dead:
                def poll(self): return 1
            yield Dead()
        with patch.object(release,'data_lease',lost):
            with self.assertRaises(release.ReleaseError): self.select(second['releaseId'],'lost-lease')
        self.assertEqual(before,(self.install/'state.json').read_bytes())
    def test_atomic_pointer_failure_keeps_previous_state_and_verified_backup(self):
        first=self.staged(); self.select(first['releaseId']); before=(self.install/'state.json').read_bytes()
        second=self.staged('b'*40,self.root/'package-b')
        with patch.object(release.os,'replace',side_effect=OSError('synthetic')):
            with self.assertRaises(OSError): self.select(second['releaseId'],'failed-pointer')
        self.assertEqual(before,(self.install/'state.json').read_bytes()); release.backup.verify_backup(self.root/'failed-pointer')
    def test_reselecting_current_version_is_idempotent(self):
        first=self.staged(); self.select(first['releaseId']); result=self.select(first['releaseId'],'unused')
        self.assertFalse(result['changed']); self.assertFalse((self.root/'unused').exists())
    def test_private_backup_inside_installation_and_unsafe_listener_are_refused(self):
        first=self.staged()
        with self.assertRaises(release.ReleaseError): release.select(self.install,first['releaseId'],self.config,self.install/'backup','unused')
        self.config.write_text(self.config.read_text().replace('127.0.0.1','0.0.0.0'))
        with self.assertRaises(release.ReleaseError): release.configuration(self.config,self.install)
    def test_initialize_cannot_overwrite_an_installation_with_a_selected_version(self):
        first=self.staged(); self.select(first['releaseId'])
        with patch.object(release,'offline') as call:
            with self.assertRaises(release.ReleaseError): release.initialize(self.install,first['releaseId'],self.config,'unused')
            call.assert_not_called()
    def test_broken_current_code_does_not_prevent_rollback_to_verified_previous_release(self):
        first=self.staged(); self.select(first['releaseId'])
        second=self.staged('b'*40,self.root/'package-b'); self.select(second['releaseId'],'backup-b')
        (self.install/'releases'/second['releaseId']/'app/Clinica.Crm.dll').write_bytes(b'broken current code')
        result=self.select(None,'rollback-broken',rollback=True)
        self.assertEqual(first['releaseId'],result['current'])

if __name__=='__main__': unittest.main()
