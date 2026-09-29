"""Instala respostas sem sobrescrever textos existentes. Somente no CRM local."""
import argparse
import http.cookiejar
import json
from pathlib import Path
import urllib.request

parser = argparse.ArgumentParser()
parser.add_argument('--configure-pilot', action='store_true')
args = parser.parse_args()
root = Path(__file__).resolve().parents[1]
catalog = json.loads((root / 'src/Clinica.Crm/wwwroot/message-library.json').read_text(encoding='utf-8'))
accounts = json.loads((Path.home() / '.codex/secrets/clinica-crm-login.json').read_text(encoding='utf-8-sig'))
opener = urllib.request.build_opener(urllib.request.HTTPCookieProcessor(http.cookiejar.CookieJar()))
csrf = None

def call(path, body=None):
    headers = {'Content-Type': 'application/json'}
    if csrf:
        headers['X-CSRF-TOKEN'] = csrf
    request = urllib.request.Request('http://127.0.0.1:5187/api/' + path,
        data=None if body is None else json.dumps(body).encode(), headers=headers)
    with opener.open(request, timeout=30) as response:
        raw = response.read()
        return json.loads(raw) if raw else None

csrf = call('session')['csrf']
call('login', {'agentId': accounts[0]['usuario'], 'password': accounts[0]['senha']})
csrf = call('session')['csrf']
existing = call('workspace')['quickReplies']
added = 0
for reply in catalog['quickReplies']:
    if any(r['id'] == reply['id'] or r['title'] == reply['title'] for r in existing):
        continue
    call('quick-replies', {'id': reply['id'], 'version': 0, 'title': reply['title'], 'text': reply['text'], 'archived': False})
    added += 1

if args.configure_pilot:
    flow = call('clinic')['config']
    # Keep existing destinations, attendants and specialties. Short titles fit native buttons.
    if [o['key'] for o in flow['options']] == ['1', '2', '3']:
        for option, title in zip(flow['options'], ['Agendar', 'Remarcar / cancelar', 'Falar com recepção']):
            option['label'] = title
    flow['greeting'] = 'Olá! Você está falando com a Clínica SemDor. Como podemos ajudar? Escolha uma das opções abaixo.'
    flow['interactiveMenuEnabled'] = True
    flow['menuEnabled'] = True
    if not flow['templateName']:
        flow['templateName'] = 'semdor_confirmacao_24h'
        flow['templateLanguage'] = 'pt_BR'
    call('clinic/config', flow)
    recall = call('recall')['config']
    if not recall['templateName']:
        recall['templateName'] = 'semdor_recall_retorno'
        recall['templateLanguage'] = 'pt_BR'
        call('recall/config', recall)

flow = call('clinic')['config']
recall = call('recall')['config']
print(json.dumps({'respostas_adicionadas': added, 'respostas_na_biblioteca': len(catalog['quickReplies']),
    'modelos_preparados': len(catalog['templates']), 'menu_ativo': flow['menuEnabled'],
    'menu_interativo': flow.get('interactiveMenuEnabled'), 'lembretes_ativos': flow['remindersEnabled'],
    'recall_ativo': recall['enabled']}, ensure_ascii=False))
