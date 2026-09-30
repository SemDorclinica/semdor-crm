"""Importa pacote revisado pela API do CRM pausado, sem ativar IA ou enviar mensagens."""
import argparse
import http.cookiejar
import json
import urllib.parse
import urllib.request
from pathlib import Path

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs):
        raise ValueError('Redirecionamento de autenticação recusado.')

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--url', required=True)
    parser.add_argument('--login-file', type=Path, required=True, help='Arquivo privado com Id e Password; fora do repositório.')
    parser.add_argument('--agent', required=True)
    parser.add_argument('--pack', type=Path, default=Path(__file__).resolve().parents[1] / 'knowledge/reception.json')
    args = parser.parse_args()
    uri = urllib.parse.urlsplit(args.url)
    if uri.username or uri.password or uri.query or uri.fragment or uri.path not in ('', '/'):
        raise ValueError('Use somente a origem do CRM, sem credenciais ou caminhos.')
    if uri.scheme != 'https' and not (uri.scheme == 'http' and uri.hostname in ('localhost', '127.0.0.1')):
        raise ValueError('HTTP permitido apenas no computador local.')
    repository = Path(__file__).resolve().parents[1]
    if args.login_file.resolve().is_relative_to(repository):
        raise ValueError('Credenciais devem ficar fora do repositório.')
    accounts = json.loads(args.login_file.read_text(encoding='utf-8-sig'))
    if isinstance(accounts, dict): accounts = [accounts]
    account = next(a for a in accounts if a['Id'] == args.agent)
    opener = urllib.request.build_opener(NoRedirect(), urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
    csrf = ''
    def request(path, body=None):
        data = json.dumps(body, ensure_ascii=False).encode() if body is not None else None
        req = urllib.request.Request(args.url.rstrip('/') + '/api/' + path, data=data,
                                     headers={'Content-Type': 'application/json', 'X-CSRF-TOKEN': csrf})
        with opener.open(req, timeout=30) as response:
            raw = response.read(10000000)
            return json.loads(raw) if raw else None
    csrf = request('session')['csrf']
    request('login', {'agentId': account['Id'], 'password': account['Password']})
    csrf = request('session')['csrf']
    state = request('ai')
    if state['config']['enabled']: raise ValueError('Pause a IA no CRM antes de importar o pacote.')
    pack = json.loads(args.pack.read_text(encoding='utf-8'))
    total = 0
    for kind, endpoint, ignored in [('knowledge', 'ai/knowledge', {'evidencePage'}), ('training', 'ai/training', {'knowledgeId'})]:
        existing = {item['id']: item for item in state[kind]}
        for item in pack[kind]:
            body = {k:v for k,v in item.items() if k not in ignored}
            old = existing.get(item['id'])
            body['version'] = old['version'] if old else 0
            # Reimportar o mesmo texto não invalida testes nem cria versões vazias.
            if old and all(old.get(k) == v for k,v in body.items() if k != 'version'): continue
            request(endpoint, body); total += 1
    result = request('ai')
    print(json.dumps({'saved':total,'enabled':result['config']['enabled'],'readiness':result['readiness']},ensure_ascii=False))

if __name__ == '__main__':
    try: main()
    except (ValueError, OSError, KeyError, StopIteration):
        print('Importação interrompida. Confira URL, arquivo privado, permissões e estado pausado; detalhes de autenticação omitidos.')
        raise SystemExit(1)
