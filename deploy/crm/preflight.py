"""Read-only server inspection. Never emit a connection string or patient rows."""
import json, os, re, shlex, subprocess
from pathlib import Path

if os.geteuid() != 0:
    raise SystemExit('Execute no console root.')
config = {}
for line in Path('/etc/clinica-tablet/portal.env').read_text().splitlines():
    if line.strip() and not line.lstrip().startswith('#') and '=' in line:
        key, raw = line.split('=', 1)
        value = shlex.split(raw)
        config[key] = value[0] if len(value) == 1 else raw
parts = dict(s.split('=', 1) for s in config['ConnectionStrings__Clinica'].split(';') if '=' in s)
database = parts.get('Database', '')
port = parts.get('Port', '')
if database != 'clinica' or not port.isdigit() or parts.get('Host') != '/var/run/postgresql':
    raise SystemExit('Conexao inesperada: conferir localmente, sem imprimir valores.')
def sql(text):
    result = subprocess.run(['runuser', '-u', 'postgres', '--', 'psql', '-X', '-q', '-t', '-A', '-p', port, '-d', database, '-v', 'ON_ERROR_STOP=1', '-c', text], capture_output=True, text=True)
    if result.returncode:
        raise SystemExit('Consulta de estrutura falhou; detalhes omitidos.')
    return result.stdout.strip()
tables = json.loads(sql("SELECT json_agg(tablename ORDER BY tablename) FROM pg_tables WHERE schemaname='public' AND tablename IN ('Agendamentos','Pacientes','Profissionais','Salas','Especialidades','ContatosCampanha','Auditoria')"))
if len(tables) != 7:
    raise SystemExit('Estrutura da agenda incompleta.')
report = {
    'server': subprocess.check_output(['hostname'], text=True).strip(),
    'database': database, 'port': int(port), 'tables': tables,
    'migration': sql('SELECT "MigrationId" FROM "__EFMigrationsHistory" ORDER BY "MigrationId" DESC LIMIT 1'),
    'portal_release': str(Path('/opt/clinica-tablet/current').resolve()),
    'bridge_user_exists': subprocess.run(['id','clinica-crm'],capture_output=True).returncode==0,
    'bridge_role_exists': sql("SELECT count(*) FROM pg_roles WHERE rolname='clinica-crm'") == '1',
    'bridge_port_in_use': bool(subprocess.check_output(['ss','-ltnH','sport = :5190'],text=True).strip()),
    'mode': 'read-only preflight; no patient rows returned; no clinical records changed',
}
print(json.dumps(report, ensure_ascii=False))

Path('/home/clinica-admin/crm-stage/preflight-report.json').write_text(json.dumps(report, indent=2))
