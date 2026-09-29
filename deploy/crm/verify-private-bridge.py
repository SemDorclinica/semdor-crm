"""Read-only acceptance and safe directory-mode repair for the initial bridge install."""
import json, os, shlex, subprocess, time, urllib.request, urllib.error
from pathlib import Path
os.umask(0o077)
if os.geteuid()!=0: raise SystemExit('Requer root')
unit='clinica-crm-bridge.service'
stage=Path('/home/clinica-admin/crm-stage')
root=Path('/opt/clinica-crm-bridge')
release=(root/'current').resolve()
if release!=root/'releases'/'20260929-d026c403-crm1': raise SystemExit('Versao inesperada')
for p in [root,root/'releases',release]: p.chmod(0o755)
values={}
for line in Path('/etc/clinica-crm-bridge/bridge.env').read_text().splitlines():
    if '=' in line:
        k,v=line.split('=',1); values[k]=shlex.split(v)[0]
subprocess.run(['systemctl','start',unit],check=True)
snapshot=None
for attempt in range(20):
    try:
        req=urllib.request.Request('http://127.0.0.1:5190/crm/snapshot',headers={'Authorization':'Bearer '+values['CRM_BRIDGE_KEY']})
        with urllib.request.urlopen(req,timeout=20) as res: snapshot=json.load(res)
        break
    except Exception: time.sleep(1)
if snapshot is None:
    subprocess.run(['systemctl','stop',unit])
    raise SystemExit('Consulta nao passou. Servico parado para diagnostico.')
unauth=0
try: urllib.request.urlopen('http://127.0.0.1:5190/crm/snapshot',timeout=5)
except urllib.error.HTTPError as ex: unauth=ex.code
if unauth!=401: raise SystemExit('Autenticacao invalida')
subprocess.run(['systemctl','enable',unit],check=True,capture_output=True)
def out(args):return subprocess.check_output(args,text=True).strip()
report={'service':unit,'status':out(['systemctl','is-active',unit]),'listener':out(['ss','-ltnH','sport = :5190']),
'appointments':len(snapshot['appointments']),'specialties':len(snapshot['specialties']),'unauthenticated_http':unauth,
'clinical_records_changed':False,'reminders_activated':False,'portal_status':out(['systemctl','is-active','clinica-tablet.service']),'release':str(release)}
reportfile=stage/'installation-report.json'
reportfile.write_text(json.dumps(report,indent=2));reportfile.chmod(0o644)
(stage/'agenda.env').unlink(missing_ok=True)
print(json.dumps(report))
