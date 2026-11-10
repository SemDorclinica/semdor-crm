"""Envia à Meta, para aprovação, o modelo do pedido de liberação de consulta.

Roda NA VPS 2 (é lá que estão o token e a conta do WhatsApp da clínica). Não guarda nem
imprime segredo: lê META_WA_TOKEN, META_WA_WABA_ID e META_WA_API_VERSION do ambiente ou do
arquivo de configuração da produção.

    sudo python3 tools/enviar-modelo-liberacao.py                 # só mostra o que seria enviado
    sudo python3 tools/enviar-modelo-liberacao.py --situacao      # como o modelo está na Meta hoje
    sudo python3 tools/enviar-modelo-liberacao.py --enviar        # envia para aprovação

O corpo é o mesmo de LiberacaoDeTravaRegras.CorpoDoModelo (repositório Clinica), onde um teste
confere que os sete campos casam com o que o código manda. Mudou lá, muda aqui.
"""
import argparse
import json
import os
import re
import sys
import urllib.error
import urllib.parse
import urllib.request

NOME = 'liberacao_de_consulta'
IDIOMA = 'pt_BR'
CORPO = (
    'Pedido de liberação nº {{1}}: consulta antes do prazo do convênio.\n\n'
    'Paciente: {{2}}\n'
    'Convênio: {{3}}\n'
    'Última consulta: {{4}}\n'
    'Nova consulta pedida: {{5}}\n'
    'Motivo: {{6}}\n'
    'Pedido por: {{7}}\n\n'
    'Toque em Liberar ou Negar. Sem resposta, o pedido expira e nada é marcado.'
)
# Um exemplo por campo: a Meta exige para avaliar o modelo. Dados fictícios.
EXEMPLOS = [
    '12',
    'Mariane Carvalho',
    'Sul América (uma consulta a cada 15 dias)',
    '10/11/2026, atendimento 2026-000123',
    '15/11/2026 às 14:00, com Dra. Patrícia',
    'Retorno com exames, pedido da médica',
    'Rayssa',
]
BOTOES = ['Liberar', 'Negar']
PRODUCAO = '/etc/semdor-crm/production.env'


def modelo():
    campos = sorted({int(n) for n in re.findall(r'\{\{(\d+)\}\}', CORPO)})
    if campos != list(range(1, len(EXEMPLOS) + 1)):
        raise SystemExit('O corpo e os exemplos não casam: confira os campos {{n}}.')
    return {
        'name': NOME,
        'language': IDIOMA,
        'category': 'UTILITY',
        'components': [
            {'type': 'BODY', 'text': CORPO, 'example': {'body_text': [EXEMPLOS]}},
            {'type': 'BUTTONS', 'buttons': [{'type': 'QUICK_REPLY', 'text': b} for b in BOTOES]},
        ],
    }


def configuracao(arquivo):
    """As três variáveis: do ambiente, e o que faltar do arquivo da produção (KEY=valor)."""
    valores = {k: os.environ.get(k, '') for k in ('META_WA_TOKEN', 'META_WA_WABA_ID', 'META_WA_API_VERSION')}
    if not all(valores[k] for k in ('META_WA_TOKEN', 'META_WA_WABA_ID')) and os.path.exists(arquivo):
        try:
            with open(arquivo, encoding='utf-8') as f:
                for linha in f:
                    chave, sep, valor = linha.strip().partition('=')
                    if sep and chave in valores and not valores[chave]:
                        valores[chave] = valor.strip().strip('"').strip("'")
        except PermissionError:
            raise SystemExit(f'Sem permissão para ler {arquivo}: rode com sudo.')
    if not valores['META_WA_TOKEN'] or not valores['META_WA_WABA_ID'].isdigit():
        raise SystemExit('Faltam META_WA_TOKEN e META_WA_WABA_ID (ambiente ou ' + arquivo + ').')
    versao = valores['META_WA_API_VERSION'] or 'v21.0'
    if not re.fullmatch(r'v\d{1,2}\.\d', versao):
        raise SystemExit('META_WA_API_VERSION inválida (ex.: v21.0).')
    return valores['META_WA_TOKEN'], valores['META_WA_WABA_ID'], versao


def chamar(metodo, url, token, corpo=None):
    dados = None if corpo is None else json.dumps(corpo, ensure_ascii=False).encode()
    pedido = urllib.request.Request(url, data=dados, method=metodo, headers={
        'Authorization': 'Bearer ' + token, 'Content-Type': 'application/json'})
    try:
        with urllib.request.urlopen(pedido, timeout=30) as r:
            return r.status, json.loads(r.read() or b'{}')
    except urllib.error.HTTPError as e:
        try:
            return e.code, json.loads(e.read() or b'{}')
        except ValueError:
            return e.code, {}


def erro_da_meta(resposta):
    """A mensagem da Meta, sem nada que possa carregar o token."""
    e = resposta.get('error') or {}
    partes = [str(e.get(k)) for k in ('error_user_title', 'error_user_msg', 'message') if e.get(k)]
    return ' — '.join(dict.fromkeys(partes)) or 'sem detalhe'


def situacao(token, waba, versao):
    url = (f'https://graph.facebook.com/{versao}/{waba}/message_templates?'
           + urllib.parse.urlencode({'name': NOME, 'fields': 'name,language,status,category,rejected_reason'}))
    codigo, resposta = chamar('GET', url, token)
    if codigo != 200:
        raise SystemExit(f'A Meta respondeu {codigo}: {erro_da_meta(resposta)}')
    return [m for m in resposta.get('data', []) if m.get('name') == NOME]


def main():
    p = argparse.ArgumentParser(description=__doc__.split('\n')[0])
    p.add_argument('--enviar', action='store_true', help='envia o modelo à Meta para aprovação')
    p.add_argument('--situacao', action='store_true', help='mostra como o modelo está na Meta')
    p.add_argument('--env', default=PRODUCAO, help='arquivo de configuração (padrão: o da produção)')
    a = p.parse_args()

    corpo = modelo()
    if not a.enviar and not a.situacao:
        print(json.dumps(corpo, ensure_ascii=False, indent=2))
        print('\nNada foi enviado. Use --situacao para consultar a Meta ou --enviar para pedir a aprovação.')
        return 0

    token, waba, versao = configuracao(a.env)
    existentes = situacao(token, waba, versao)
    for m in existentes:
        motivo = m.get('rejected_reason')
        print(f"{m.get('name')} ({m.get('language')}): {m.get('status')}"
              + (f' — motivo: {motivo}' if motivo and motivo != 'NONE' else ''))
    if a.situacao and not a.enviar:
        if not existentes:
            print(f'O modelo {NOME} ainda não existe nesta conta.')
        return 0

    if any(m.get('language') == IDIOMA for m in existentes):
        print(f'O modelo {NOME} ({IDIOMA}) já existe: nada foi enviado. Para mudar o texto, edite-o no '
              'WhatsApp Manager — e mude também o CorpoDoModelo no Clinica, senão o CRM volta ao texto livre.')
        return 0

    codigo, resposta = chamar('POST', f'https://graph.facebook.com/{versao}/{waba}/message_templates', token, corpo)
    if codigo not in (200, 201):
        print(f'A Meta recusou o envio ({codigo}): {erro_da_meta(resposta)}', file=sys.stderr)
        return 1
    print(f"Enviado para aprovação: {NOME} ({IDIOMA}) — situação {resposta.get('status', 'PENDING')}, "
          f"categoria {resposta.get('category', 'UTILITY')}.")
    print('Confira com --situacao. Aprovado, o CRM passa a usá-lo sozinho no próximo pedido de liberação.')
    return 0


if __name__ == '__main__':
    sys.exit(main())
