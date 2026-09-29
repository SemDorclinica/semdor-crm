"""Update only the private CRM bridge after isolated PostgreSQL validation."""
import hashlib,json,os,subprocess,tarfile,time,urllib.request,urllib.error
from pathlib import Path

STAGE=Path('/home/clinica-admin/crm-stage')
BASE=Path('/opt/clinica-crm-bridge')
UNIT='clinica-crm-bridge.service'
os.umask(0o077)

def run(args):
    r=subprocess.run(args,capture_output=True,text=True)
    if r.returncode:
        (STAGE/'recall-update-error.log').write_text(r.stdout+'\n'+r.stderr)
        raise RuntimeError('Etapa falhou: '+args[0]+'. Diagnóstico privado preservado.')
    return r.stdout.strip()
def sql(q):
    return run(['runuser','-u','postgres','--','psql','-X','-q','-t','-A','-p','45432','-d','clinica','-v','ON_ERROR_STOP=1','-c',q])
def counts():
    return sql('SELECT json_build_object(\'agenda\',(SELECT count(*) FROM "Agendamentos"),\'atendimentos\',(SELECT count(*) FROM "Atendimentos"),\'recall\',(SELECT count(*) FROM "Acompanhamentos"),\'historico\',(SELECT count(*) FROM "ContatosAcompanhamento"),\'contatos\',(SELECT count(*) FROM "ContatosCampanha"))')
def main():
    if os.geteuid()!=0: raise RuntimeError('Requer root.')
    archive=STAGE/'recall-linux.tar.gz'
    expected=(STAGE/'recall-linux.sha256').read_text().strip()
    digest=hashlib.sha256(archive.read_bytes()).hexdigest()
    if digest!=expected: raise RuntimeError('Pacote não corresponde ao checksum.')
    previous=(BASE/'current').resolve()
    if not previous.is_relative_to(BASE/'releases') or not previous.exists():raise RuntimeError('Instalação inesperada.')
    release=BASE/'releases'/('recall-'+digest[:16])
    if release.exists():raise RuntimeError('Release já existe; conferir relatório anterior.')
    before=counts()
    release.mkdir(mode=0o755);release.chmod(0o755)
    with tarfile.open(archive,'r:gz') as tar:
        for item in tar.getmembers():
            if not (release/item.name).resolve().is_relative_to(release) or not (item.isdir() or item.isfile()):raise RuntimeError('Arquivo inseguro no pacote.')
        tar.extractall(release,filter='data')
    for p in release.rglob('*'):p.chmod(0o755 if p.is_dir() else 0o644)
    for name in ['Clinica.Crm.Bridge','ValidateRecall']:(release/name).chmod(0o755)
    validation=run(['runuser','-u','postgres','--',str(release/'ValidateRecall')])
    # Only the fields needed for performed-session dates; no notes or prescriptions.
    grants=[('SELECT ("PacienteId","Modalidade","Data","RealizadoEm","EstornadoEm")','"Atendimentos"'),('SELECT','"Acompanhamentos"'),('SELECT','"Consentimentos"'),('SELECT, INSERT','"ContatosAcompanhamento"')]
    # Preserve ACLs as an operator reference before granting the feature's access.
    acl=sql("SELECT json_agg(row_to_json(x)) FROM (SELECT relname,relacl FROM pg_class WHERE relname IN ('Atendimentos','Acompanhamentos','Consentimentos','ContatosAcompanhamento')) x")
    (STAGE/'recall-prior-acl.json').write_text(acl)
    statements=';'.join('GRANT '+priv+' ON '+table+' TO "clinica-crm"' for priv,table in grants)
    seq=sql("SELECT pg_get_serial_sequence('\"ContatosAcompanhamento\"','Id')")
    if seq:statements+=';GRANT USAGE ON SEQUENCE '+seq+' TO "clinica-crm"'
    sql('BEGIN;'+statements+';COMMIT;')
    # Do not alter any clinical table structure or existing rows.
    key=dict(line.split('=',1) for line in Path('/etc/clinica-crm-bridge/bridge.env').read_text().splitlines() if '=' in line)['CRM_BRIDGE_KEY'].strip('"')
    try:
        link=BASE/'recall-next';link.symlink_to(release,target_is_directory=True);link.replace(BASE/'current')
        run(['systemctl','restart',UNIT])
        snapshot=None
        for _ in range(20):
            try:
                request=urllib.request.Request('http://127.0.0.1:5190/crm/recall',headers={'Authorization':'Bearer '+key})
                with urllib.request.urlopen(request,timeout=30) as response:snapshot=json.load(response)
                break
            except Exception:time.sleep(1)
        if snapshot is None:raise RuntimeError('Consulta real de recall falhou.')
        noauth=0
        try:urllib.request.urlopen('http://127.0.0.1:5190/crm/recall',timeout=5)
        except urllib.error.HTTPError as ex:noauth=ex.code
        if noauth!=401:raise RuntimeError('Verificação de autenticação falhou.')
        report={'service':run(['systemctl','is-active',UNIT]),'release':str(release),'previous_release':str(previous),'postgres_validation':validation,'candidates':len(snapshot['candidates']),'existing_recalls':sum(c['kind']=='existing' for c in snapshot['candidates']),'unauthenticated_http':noauth,'counts_before':json.loads(before),'counts_after':json.loads(counts()),'clinical_schema_changed':False,'automations_enabled':False,'portal_service':run(['systemctl','is-active','clinica-tablet.service'])}
        (STAGE/'recall-update-report.json').write_text(json.dumps(report,indent=2,ensure_ascii=False));(STAGE/'recall-update-report.json').chmod(0o644)
        print(json.dumps(report,ensure_ascii=False))
    except Exception:
        rollback=BASE/'recall-rollback';rollback.symlink_to(previous,target_is_directory=True);rollback.replace(BASE/'current');run(['systemctl','restart',UNIT]);raise

if __name__=='__main__':
    try:main()
    except Exception as ex:print('Atualização interrompida: '+str(ex));raise SystemExit(1)
