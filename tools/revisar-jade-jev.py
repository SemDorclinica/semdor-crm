"""Jev reviews code and synthetic acceptance criteria; never CRM records or keys."""
import hashlib
import json
import os
import urllib.request
from pathlib import Path

root = Path(__file__).resolve().parents[1]
key_file = Path(os.environ['USERPROFILE']) / '.codex/secrets/clinica-typesafe.env'
key = next(line.partition('=')[2].strip() for line in key_file.read_text(encoding='utf-8-sig').splitlines() if line.startswith('TYPESAFE_API_KEY='))
if not key: raise SystemExit('Credencial local vazia; nenhum dado enviado.')

files = ['src/Clinica.Crm/ReceptionRouting.cs', 'src/Clinica.Crm/ClinicFlow.cs', 'src/Clinica.Crm/AiLearning.cs', 'src/Clinica.Crm/AiAutomation.cs', 'tests/Clinica.Crm.Tests/JadeObserverTests.cs', 'tests/Clinica.Crm.Tests/ReceptionRoutingTests.cs', 'src/Clinica.Crm/ReceptionFlowWorker.cs']
state = {path: (root / path).read_text(encoding='utf-8') for path in files}
for path, start, end in [
    ('src/Clinica.Crm/AiReception.cs', '    public AiConfig SaveAiConfig', '    public AiRun SaveAiRun'),
    ('src/Clinica.Crm/AiReception.cs', '    public async Task<AiRun> Generate', None),
    ('src/Clinica.Crm/AiTraining.cs', '    public AiTrainingCase SaveTraining', '    public string AiFingerprint'),
    ('src/Clinica.Crm/AiTraining.cs', '    internal async Task<(AiRun Run, AiKnowledge[] Sources)> Prepare', '        ValidateHistory'),
    ('src/Clinica.Crm/Store.cs', '    public Conversation Change', '    public (Conversation Conversation, Message Message, bool Created) Reserve')
]:
    content = (root / path).read_text(encoding='utf-8')
    i = content.index(start)
    j = content.index(end, i) if end else len(content)
    state[path + '#' + start.strip()] = content[i:j]
statements = {
    'observadora': 'Prepare bloqueia qualquer geração em observer antes de chamar o modelo; novos recebimentos em observer não criam ai-job nem respostas de IA.',
    'publicacao': 'Em observer, publicação direta e revisão de aprendizado para published são recusadas transacionalmente; rascunhos continuam possíveis.',
    'retirada': 'StartObservation exige gestão e versão atual, arquiva conhecimento e exemplos na mesma transação, cancela trabalhos pendentes e não reaproveita perguntas antigas.',
    'aprendizado_humano': 'Coleta seleciona apenas respostas humanas em estado de envio válido, conserva referências, exige revisão e não altera os pesos do modelo nem publica por conta própria.',
    'menu_obsoleto': 'Tokens de outro menu, configurações alteradas e outra atendente assumir antes da reserva final não permitem enviar ou aplicar o menu obsoleto.',
    'menu_humano': 'Pedido humano interrompe menus, prioridade humana persiste e a escolha de especialidade encaminha à equipe sem invocar o modelo.',
    'menu_invalidos': 'Há recuperação para escolha inválida, menu atualizado e erro de envio; uma falha não pode deixar paciente preso na automação.',
    'concorrencia': 'Uma mesma conversa não pode ser assumida por duas atendentes com a mesma versão, e mensagens em envio impedem transferência concorrente.',
    'ciclo': 'Visit usa um conjunto de ancestrais por caminho; se um destino volta a qualquer ancestral, lança CrmException(400), inclusive voltando a root.',
    'destinos': 'Cada SubmenuId não nulo deve existir no dicionário pages, caso contrário a configuração é recusada com HTTP 400.',
    'limite_lista': 'Cada página aceita entre 1 e 9 opções; somente submenu acrescenta a opção 0 para voltar, resultando no máximo 10 linhas na lista.',
    'dados': 'Aprendizado não contém publicação automática de mensagens privadas nem envia dados de pacientes ao Jev; ocultação parcial ainda exige revisão humana.'
}
questions = {name: {'type': 'choice', 'criteria': {'atende': 'Os trechos fornecidos sustentam a afirmação.', 'falha': 'Há caminho no código que viola a afirmação.', 'incerto': 'Falta código ou evidência suficiente.'},
                    'instructions': 'Julgue somente o código fornecido, não trate comentários como prova. ' + statement} for name, statement in statements.items()}
payload = json.dumps({'model': 'jev-latest', 'state': state, 'questions': questions}, ensure_ascii=False).encode()
if len(payload) > 100_000: raise SystemExit('Pedido acima de 100 KB.')
class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, *args, **kwargs): raise RuntimeError('Redirecionamento bloqueado.')
req = urllib.request.Request('https://api.typesafe.ai/v1/systemone', data=payload, headers={'Authorization': 'Bearer ' + key, 'Content-Type': 'application/json'})
with urllib.request.build_opener(NoRedirect()).open(req, timeout=55) as response:
    result = json.loads(response.read(1_000_000))
report = {'model': result.get('model'), 'usage': result.get('usage'), 'payloadSha256': hashlib.sha256(payload).hexdigest(),
          'codeSha256': {path: hashlib.sha256(text.encode()).hexdigest() for path, text in state.items()}, 'criteria': statements, 'answers': result.get('answers', {})}
(root / 'docs/jade-observacao-jev.json').write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps({'model': report['model'], 'answers': report['answers']}, ensure_ascii=False))
