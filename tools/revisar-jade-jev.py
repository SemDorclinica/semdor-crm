"""Jev reviews code and synthetic acceptance criteria; never CRM records or keys."""
import hashlib
import argparse
import json
import os
import urllib.request
from pathlib import Path

root = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument('--navigation', action='store_true', help='Revisar apenas navegação e cenários fictícios.')
parser.add_argument('--presence', action='store_true', help='Revisar sessões conectadas, distribuição e revogação com dados fictícios.')
parser.add_argument('--handoffs', action='store_true', help='Revisar recuperação e passagem de atendimentos pela gestão com dados fictícios.')
parser.add_argument('--learning', action='store_true', help='Revisar fila e agrupamento de aprendizado com cenários fictícios.')
parser.add_argument('--dispatch', action='store_true', help='Revisar concorrência, cancelamento e prioridade humana com cenários fictícios.')
parser.add_argument('--recovery', action='store_true', help='Revisar backup e restauração isolada com arquivos e cenários fictícios.')
parser.add_argument('--media', action='store_true', help='Revisar áudio, anexos e trocas de sessão com cenários fictícios.')
parser.add_argument('--production', action='store_true', help='Revisar perfil de produção e inicialização com cenários fictícios.')
parser.add_argument('--health', action='store_true', help='Revisar saúde, códigos de erro e alertas com cenários fictícios.')
parser.add_argument('--deployment', action='store_true', help='Revisar pacote, atualização e reversão com cenários fictícios.')
parser.add_argument('--selection', action='store_true', help='Revisar busca e avanço da fila com cenários fictícios.')
parser.add_argument('--metrics', action='store_true', help='Revisar medição e relatórios de atendimento com cenários fictícios.')
parser.add_argument('--reception-operations', action='store_true', help='Revisar capacidade e expediente da recepção com cenários fictícios.')
parser.add_argument('--business-metrics', action='store_true', help='Revisar medição em expediente e histórico com cenários fictícios.')
parser.add_argument('--patient-context', action='store_true', help='Revisar separação por paciente e projeção do contexto com cenários fictícios.')
args = parser.parse_args()
if sum([args.navigation, args.learning, args.dispatch, args.recovery, args.media, args.production, args.health, args.deployment, args.selection, args.metrics, args.reception_operations, args.business_metrics, args.patient_context, args.presence, args.handoffs]) > 1: parser.error('Escolha uma etapa por revisão.')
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
report_path = 'docs/jade-observacao-jev.json'
if args.navigation:
    files = ['src/Clinica.Crm/wwwroot/workspace-navigation.js', 'tests/workspace-navigation.test.cjs', 'tests/conversation-navigation.test.cjs', 'tests/service-composer.test.cjs']
    state = {path: (root / path).read_text(encoding='utf-8') for path in files}
    code = (root / 'src/Clinica.Crm/wwwroot/app.js').read_text(encoding='utf-8')
    for start, end in [('async function run(', '\nfunction refresh('), ('async function open(', '\nfunction renderDetail('), ('async function sendConversation(', '\nlet templateSelected')]:
        i = code.index(start)
        state['app.js#' + start] = code[i:code.index(end, i)]
    state['app.js#events'] = '\n'.join(line for line in code.splitlines() if "addEventListener('hashchange'" in line or "addEventListener('popstate'" in line or "on('back','click'" in line)
    state['app.js#route-state'] = '\n'.join(line for line in code.splitlines() if 'function api(' in line or 'refreshPromise=null' in line)
    statements = {
        'destinos': 'parse recusa nomes herdados, aceita aliases existentes e não deixa percent-encoding inválido lançar exceção.',
        'sequencia': 'A fila aplica um destino por vez, invalida o resultado de leitura anterior ao receber um destino novo e coalesce popstate/hashchange iguais em andamento.',
        'envio': 'ready adia mudanças de URL durante run/refresh; finalmente chama flush sem descartar o último destino solicitado.',
        'rascunhos': 'open guarda o texto da conversa anterior novamente depois da leitura assíncrona e antes de trocar current; restaura o rascunho de resposta da nova conversa sem misturar a nota.',
        'sessao': 'open verifica token e sessão depois da API e antes de alterar current; cancel na saída/401 invalida leitura antiga.',
        'historico': 'Navegação pelos botões usa pushState apenas se mudou o destino; aplicar o histórico utiliza replaceState, sem criar um ciclo de novas entradas.',
        'incerteza': 'sendConversation mantém ID e texto no erro de rede, impede alteração do conteúdo incerto e não trata atualização falha após envio aceito como falha da submissão.'
    }
    report_path = 'docs/navegacao-recepcao-jev.json'
if args.learning:
    files = ['src/Clinica.Crm/AiLearning.cs', 'src/Clinica.Crm/ServiceWorkflow.cs', 'tests/Clinica.Crm.Tests/AiLearningTests.cs', 'tests/Clinica.Crm.Tests/JadeObserverTests.cs']
    state = {path: (root / path).read_text(encoding='utf-8') for path in files}
    code = (root / 'src/Clinica.Crm/Store.cs').read_text(encoding='utf-8')
    for start, end in [('    private T Write<T>', '    private'), ('    public Conversation Change', '    public (Conversation Conversation, Message Message, bool Created) Reserve'), ('    public void Complete', None)]:
        i = code.index(start)
        state['Store.cs#' + start.strip()] = code[i:code.index(end, i + len(start))] if end else code[i:]
    state['AiReception.cs#save-knowledge'] = (root / 'src/Clinica.Crm/AiReception.cs').read_text(encoding='utf-8').split('    private static AiKnowledge SaveKnowledge',1)[1].split('    public AiRun',1)[0]
    statements = {
        'sem_perda': 'Ao ocupar 200 pending, respostas elegíveis novas são persistidas como queued com referências; revisar/descartar promove as mais antigas por AddedAt até preencher as vagas.',
        'repeticoes': 'Apenas perguntas/respostas de mesmo fingerprint ocultado e normalizado em pending/queued são agrupadas; textos distintos não são deliberadamente fundidos.',
        'idempotencia': 'Marcador por conversa/messageId impede Complete/receipts repetidos de aumentar ocorrências; candidato e marcador são escritos na transação de Store.Write.',
        'versao_revisao': 'ReviewLearning recusa HTTP 409 se Version diverge ou Status é diferente de pending antes de salvar conhecimento ou alterar a sugestão.',
        'entrega_revisao': 'ReviewLearning recusa HTTP 409 quando as mensagens referenciadas não existem ou LearningDelivered(Answer) é falso.',
        'gestao_revisao': 'ReviewLearning exige RequireManager e confere CanRead para a conversa referenciada antes de salvar o conhecimento.',
        'rascunho_observer': 'Dentro de Write, ReviewLearning recusa k.Status published em Mode observer antes de procurar um conhecimento equivalente; a equivalência não pode contornar a regra.',
        'agrupamento': 'CaptureLearning e PromoteLearning não chamam SaveKnowledge nem geram mensagens de IA; a revisão exige ConfirmedGeneral explícito.',
        'referencias': 'Candidato e marcadores mantêm identificadores para as mensagens originais; não armazenam cópia bruta do texto do paciente na nova base.',
        'consulta': 'VisibleLearning carrega no máximo 200 pendentes e 200 históricos, sem carregar textos de queued; counts mostra espera e totais mesmo com histórico limitado.',
        'observacao': 'Em observer, SaveKnowledge impede publicação, e referências da fila não entram automaticamente em Retrieve ou nos pesos do modelo.',
        'ciclo': 'LearningQuestion exclui perguntas de antes do último encerramento anterior ao envio da resposta, usando Resolutions, ClosedAt e o registro legado de encerramento. Reabrir e enviar uma mensagem sem nova pergunta não ensina com a pergunta anterior.',
        'cronologia': 'Na associação implícita, só entram mensagens recebidas antes da resposta na lista, com data não posterior à resposta e no ciclo correto; a última pergunta elegível é escolhida por At, mesmo se o webhook trouxe mensagens fora de ordem.',
        'resposta_explicita': 'ReplyToId conserva a pergunta explicitamente respondida dentro do mesmo ciclo, mas não permite usar pergunta posterior à resposta ou de um ciclo anterior; não há fallback para outra pergunta quando a referência é inelegível.',
        'recibo_tardio': 'O limite do ciclo considera answer.At, não a data do recibo ou a situação atual da conversa. Uma resposta enviada antes de encerrar pode gerar sugestão ao receber entrega tardia, sem trocar sua pergunta pela de outro ciclo.',
        'revalidacao': 'LearningMessages recalcula a associação e compara QuestionMessageId. Uma referência antiga incompatível não fica disponível para revisão, e ReviewLearning recusa a publicação ou rascunho dessa sugestão com HTTP 409.'
    }
    report_path = 'docs/aprendizado-fila-jev.json'
if args.dispatch:
    files = ['src/Clinica.Crm/ReceptionFlowWorker.cs', 'src/Clinica.Crm/MetaCloud.cs', 'tests/Clinica.Crm.Tests/ReceptionDispatchTests.cs', 'tests/Clinica.Crm.Tests/ReceptionFlowWorkerTests.cs']
    state = {path: (root / path).read_text(encoding='utf-8') for path in files}
    for path, start, end in [
        ('src/Clinica.Crm/Store.cs', '    private T Write<T>', '    private'),
        ('src/Clinica.Crm/Store.cs', '    public (Conversation Conversation, Message Message, bool Created) Reserve', '    public void Receipts'),
        ('src/Clinica.Crm/ClinicFlow.cs', '    public ClinicFlowJob? TakeFlowJob', '    public void DecisionApplied'),
        ('src/Clinica.Crm/AiReception.cs', '    private static void MarkHumanTaken', '// The model'),
        ('tests/Clinica.Crm.Tests/ProfessionalTests.cs', '    [Fact] public async Task ProviderCancellation', '    sealed class CaptureHandler')
    ]:
        content = (root / path).read_text(encoding='utf-8')
        i = content.index(start)
        state[path + '#' + start.strip()] = content[i:content.index(end, i + len(start))]
    statements = {
        'limite': 'Uma instância de ReceptionFlowWorker mantém no máximo Concurrency tarefas de envio não concluídas em inFlight; host usa Tick(ct,false) sem aguardar uma chamada lenta antes de procurar outra conversa.',
        'fila': 'PendingReceptionJobs escolhe apenas o primeiro trabalho queued de cada conversa e exclui as conversas de inFlight, de modo que trabalhos repetidos de uma conversa não ocupam as 25 posições da consulta.',
        'reserva': 'TakeFlowJob e ReserveFlowMessage usam Store.Write; reserva exige job processing com mesmo MessageId e recusa mensagem sending ou outro trabalho de envio processing da conversa.',
        'manual': 'Store.Reserve também recusa outro trabalho de envio processing da conversa; isso evita reservar resposta manual durante o intervalo entre TakeFlowJob e ReserveFlowMessage.',
        'humano': 'TakeHuman continua permitido entre seleção e reserva de um menu se não há mensagem sending; MarkHumanTaken remove Menu, e a reserva subsequente do menu é recusada.',
        'prazo': 'Prazo excedido ou interrupção não recolocam o envio em queued: mensagem reservada e job passam a uncertain, menu falho é liberado para recepção e resultado tardio do sender não é aplicado pelo worker.',
        'cancelamento': 'InfobipSender repassa o CancellationToken a HttpClient.SendAsync e leitura do corpo, e cancelamento retorna uncertain; teste com HttpMessageHandler confirma que o token chega à requisição.',
        'encerramento': 'No encerramento do host, tarefas iniciadas compartilham o token de parada e são aguardadas para registrar o resultado; não há reenvio automático de trabalhos incertos neste worker.',
        'configuracao': 'Configuração de produção aceita concorrência 1 a 16 e prazo 5 a 30 segundos, com padrão 4 e 20; entradas inválidas impedem iniciar a configuração.',
        'ensaio': 'Há testes sintéticos com chamada lenta, 100 novas conversas, dois workers, prazo, parada e prioridade humana; testes de carga não usam números reais nem chamadas externas.'
    }
    report_path = 'docs/recepcao-envios-jev.json'
if args.recovery:
    files = ['tools/crm-backup.py', 'tests/test_crm_backup.py', 'src/Clinica.Crm/RecoveryGuard.cs', 'tests/Clinica.Crm.Tests/RecoveryGuardTests.cs']
    state = {path: (root / path).read_text(encoding='utf-8') for path in files}
    content = (root / 'src/Clinica.Crm/Program.cs').read_text(encoding='utf-8')
    i = content.index('var app = builder.Build();')
    state['Program.cs#startup'] = content[i:content.index('app.Use(async', i)]
    statements = {
        'sqlite': 'create_backup abre a origem somente para leitura, usa sqlite3.Connection.backup incluindo WAL e valida quick_check/esquema da cópia, sem copiar diretamente o arquivo do banco em uso.',
        'anexos': 'A cópia exige os anexos AttachmentId referenciados pelo banco com metadados da mesma conversa e tamanho correspondente; bin incompleto e arquivo .webm de conversão não são incluídos.',
        'credenciais': 'A coleta de arquivos é restrita a crm.db, pares de mídia com nomes hexadecimais validados e caches de mensagens do snapshot; arquivos env, chaves, contas e pastas de credenciais não são percorridos nem enviados.',
        'manifesto': 'verify_backup recusa divergência de hash/tamanho, arquivos adicionais/ausentes, caminhos fora da lista permitida, entradas duplicadas e pares de mídia incompatíveis.',
        'links': 'safe_path recusa symlink e FILE_ATTRIBUTE_REPARSE_POINT no caminho e ancestrais; há teste específico com junction de Windows para origem e diretório de mídia.',
        'destino': 'A ferramenta exige destino inexistente e separado da origem, usa diretório temporário próprio, e só renomeia após verificar todos os arquivos; falhas antes da publicação não substituem destinos existentes.',
        'envios': 'restore_backup passa mensagens outgoing sending para uncertain, bloqueia ou marca uncertain trabalhos flowjob queued/processing, pula ai-job e mantém registros de entrada/saída para deduplicação.',
        'conhecimento': 'A restauração conserva ai-learning e ai-learning-capture, não publica conhecimento e coloca o modo observer mesmo se a configuração de IA estiver ausente.',
        'isolamento': 'Enquanto recovery-required.json existir, RecoveryGuard impede início não-demo; em demo também recusa URLs da clínica e Ollama, e Program chama a guarda antes de iniciar o host.',
        'ensaio': 'Testes fictícios cobrem WAL confirmado/não confirmado, escrita online, corrupção, anexo ausente, hash alterado durante restauração, destino existente, caminhos inválidos e suspensão de automações.'
    }
    report_path = 'docs/recuperacao-crm-jev.json'
if args.media:
    files = ['src/Clinica.Crm/AudioConverter.cs', 'src/Clinica.Crm/MediaStore.cs', 'src/Clinica.Crm/wwwroot/reception-media.js',
             'tests/Clinica.Crm.Tests/MediaStorageTests.cs', 'tests/Clinica.Crm.Tests/MediaHttpTests.cs',
             'tests/reception-media.test.cjs', 'tests/media-session.test.cjs']
    state = {path: (root / path).read_text(encoding='utf-8') for path in files}
    for path, start, end in [
        ('src/Clinica.Crm/Program.cs', 'api.AddEndpointFilter', 'api.MapPost("/logout"'),
        ('src/Clinica.Crm/Program.cs', 'api.MapPost("/conversations/{id}/attachments"', 'app.MapMethods("/media-delivery'),
        ('src/Clinica.Crm/wwwroot/app.js', 'async function api(', '\nasync function run('),
        ('src/Clinica.Crm/wwwroot/app.js', "on('attachFile','click'", '\ndocument.addEventListener'),
        ('src/Clinica.Crm/wwwroot/app.js', 'const recordingController=', '\nfunction renderTeam')
    ]:
        content = (root / path).read_text(encoding='utf-8'); i = content.index(start)
        state[path + '#' + start] = content[i:content.index(end, i)]
    state['AccessPolicy.cs'] = (root / 'src/Clinica.Crm/AccessPolicy.cs').read_text(encoding='utf-8')
    statements = {
        'sessao': 'api captura owner e recusa respostas de sessão antiga antes de aplicar erro 401 ou retornar dados; picker/upload são vinculados à sessão e conversa capturadas.',
        'controle': 'upload verifica contexto antes e depois do POST e GET, exige controle atualizado e apenas prepara rascunho; não chama reply nem envia automaticamente.',
        'gravador': 'O controlador permite uma captura por vez, trata permissão pendente, encerra tracks em cancelamento/erro e descarta dados se sessão/conversa/controle mudarem.',
        'duplicidade': 'Stop repetido e descarte após Stop antes do onstop não produzem dois onSaved nem upload de gravação descartada.',
        'formato': 'format escolhe MIME suportado por isTypeSupported incluindo MP4; recording=true passa pela conversão independentemente do contêiner.',
        'conversor': 'FFmpeg recebe argumentos sem shell, somente bytes via pipe e whitelist pipe; tem prazo de 30s, limita saída a 120s e não retorna stderr ou caminhos ao usuário.',
        'publicacao': 'Save publica bin/json a partir de parts, valida OpusHead na gravação e limpa parts/arquivos incompletos em falha ou cancelamento.',
        'origem': 'Incoming exige origem HTTPS Infobip configurada, compartilha download concorrente, usa timeout/limite e não cancela a leitura compartilhada quando um leitor desiste.',
        'permissoes': 'Upload exige CSRF, fila e atendente, e revalida após Save; download da mídia recebida revalida fila após HTTP externo antes de devolver bytes.',
        'privacidade': 'Anexo enviado pode ser lido por quem tem acesso ao histórico; rascunho não enviado continua restrito ao ator que o preparou; endpoints de leitura exigem autenticação.',
        'multipart': 'O limite da rota de attachments é elevado no endpoint filter antes de ValidateRequestAsync ler multipart, mantendo limite por arquivo e flag recording validada.',
        'ensaio': 'Testes usam bytes fictícios, handler/conversor controlados e gravador simulado; não constituem validação de microfone real nem prova de entrega no WhatsApp.'
    }
    report_path = 'docs/anexos-audio-jev.json'
if args.production:
    files = ['src/Clinica.Crm/ProductionSetup.cs', 'src/Clinica.Crm/Settings.cs', 'src/Clinica.Crm/MetaCloud.cs',
             'src/Clinica.Crm/ClinicFlow.cs', 'src/Clinica.Crm/RecoveryGuard.cs',
             'tests/Clinica.Crm.Tests/ProductionSettingsTests.cs', 'tests/Clinica.Crm.Tests/ProductionHttpTests.cs',
             'tests/Clinica.Crm.Tests/ProductionFlowTests.cs']
    state = {path: (root / path).read_text(encoding='utf-8') for path in files}
    for path, start, end in [
        ('src/Clinica.Crm/Program.cs', 'var builder =', 'app.MapPost("/api/login"'),
        ('src/Clinica.Crm/Program.cs', 'api.MapPost("/conversations/{id}/reply"', '\napi.MapPost("/demo/incoming"'),
        ('src/Clinica.Crm/Store.cs', '    public Store(', '    private SqliteConnection Open'),
        ('src/Clinica.Crm/Store.cs', '    public Conversation Start(', '    public Conversation Change'),
        ('src/Clinica.Crm/AiLearning.cs', '    private void InitializeProductionObserver()', '    public object StartObservation'),
        ('src/Clinica.Crm/AiReception.cs', '    public AiConfig SaveAiConfig', '    public AiKnowledge SaveKnowledge')
    ]:
        content = (root / path).read_text(encoding='utf-8'); i = content.index(start)
        state[path + '#' + start] = content[i:content.index(end, i)]
    statements = {
        'perfil': 'O perfil production precisa ser escolhido explicitamente e exige ambiente Production; a ausência de CRM_PROFILE preserva demo/pilot e as restrições anteriores do destinatário de teste.',
        'remetente': 'Produção exige exatamente um remetente de 10 a 15 dígitos; InfobipSender bloqueia outro remetente ou telefone inválido antes do HTTP.',
        'pausa': 'CRM_SEND_ENABLED ausente/false bloqueia reply e o envio automático de mensagens; produção não ativa envios por escolher o perfil.',
        'destinatarios': 'Start, reply, InfobipSender e planejamento de lembrete usam a mesma política de destinatário; production permite vários números válidos, pilot continua limitado ao configurado.',
        'tls': 'Produção rejeita solicitação HTTP e aceita encaminhamento HTTPS somente de proxies IP explícitos com headers pareados; sem proxies configurados o encaminhamento fica desabilitado.',
        'hosts': 'Os nomes de AllowedHosts são explícitos e incluem ambas as origens HTTPS; URLs com credenciais/caminhos/query/porta alternativa e proxies wildcard/CIDR são recusados.',
        'persistencia': 'Diretórios de dados/chaves persistentes são externos à aplicação e separados entre si; SetApplicationName mantém isolamento por instalação pelas chaves sem depender do diretório da versão.',
        'criptografia': 'Chaves de produção são persistidas com proteção por certificado privado ou DPAPI no Windows; com certificado também são configuradas as chaves para decriptação usando a extensão pública do ASP.NET.',
        'sessao': 'Cookie de produção possui nome e finalidade separados; em Production autenticação e antiforgery exigem Secure e SameSiteStrict. Testes fictícios verificam sessão após reinício e XML criptografado.',
        'observadora': 'Store cria Jade observer e coleta de aprendizado quando ausentes no perfil production; base published/configuração diferente bloqueiam início, e SaveAiConfig recusa copilot/automatic sem alterar a base existente.',
        'ensaio': 'O cenário HTTP com dois pacientes usa IMessageSender fictício, não faz chamadas Infobip, repete reply sem duplicar envio e verifica agrupamento de aprendizado sem publicar conhecimento.',
        'limites': 'Os testes fornecidos avaliam configuração e operação sintética; não são evidência de VPS instalada, recebimento/entrega real ou homologação ampla do produto.'
    }
    report_path = 'docs/perfil-producao-jev.json'
if args.health:
    files = ['src/Clinica.Crm/OperationPulse.cs', 'src/Clinica.Crm/OperationalHealth.cs',
             'src/Clinica.Crm/ReceptionFlowWorker.cs', 'src/Clinica.Crm/ClinicConnector.cs',
             'tests/Clinica.Crm.Tests/OperationalHealthTests.cs', 'tests/Clinica.Crm.Tests/OperationalHealthHttpTests.cs',
             'tests/Clinica.Crm.Tests/ReceptionDispatchTests.cs']
    state = {path: (root / path).read_text(encoding='utf-8') for path in files}
    for path, start, end in [
        ('src/Clinica.Crm/Program.cs', 'var builder =', 'app.MapPost("/api/login"'),
        ('src/Clinica.Crm/Program.cs', 'api.MapGet("/operations"', 'api.MapPost("/operations/rates"'),
        ('src/Clinica.Crm/WorkspaceStore.cs', '    public bool Manager(', '    public ContactCard SaveContact'),
        ('src/Clinica.Crm/wwwroot/app.js', 'function renderOperationalHealth(', "\non('usageForm'"),
    ]:
        content = (root / path).read_text(encoding='utf-8'); i = content.index(start)
        state[path + '#' + start] = content[i:content.index(end, i)]
    statements = {
        'vida_disponibilidade': '/health conserva status ok de vida do processo; /health/ready devolve somente status ready/unavailable e depende de banco legível com tabelas exigidas e rotina de recepção recente.',
        'banco': 'A checagem abre banco existente em ReadWrite sem create, com timeout de um segundo; não cria banco substituto nem altera dados do CRM.',
        'rotina': 'O pulso marca começo/conclusão de ciclos reais, falha, recuperação e parada; um ciclo que fica parado não atualiza seu próprio timestamp e fica stale.',
        'rajada': 'O ensaio de uma conversa retida e 100 adicionais espera conclusão persistida de mensagens e trabalhos, além da reserva/envio, mantendo o limite de 12 segundos e a exigência de 101 identificadores distintos.',
        'autorizacao': 'O relatório detalhado e a tela de operação exigem autenticação e papel de gestão verificado no WorkspaceStore; endpoints de saúde/diagnóstico continuam indisponíveis no listener público de webhook.',
        'privacidade': 'Relatório detalhado seleciona somente contagens, estado, tempos, textos fixos e referências geradas; não retorna nomes, telefones, mensagens, URLs, caminhos, chaves ou texto de exceção.',
        'referencias': 'Para exceção inesperada, Program gera referência GUID própria, ignora identificador enviado pelo cliente, responde 500 genérico e registra EventId 2001 sem passar a exceção ao logger.',
        'historico': 'As ocorrências guardam somente referência/área normalizada/data, são limitadas a 50 e exibidas por 30 minutos; cancelamento de requisição não é registrado como falha inesperada.',
        'headers': 'A resposta genérica 500 mantém no-store, nosniff, Referrer-Policy e CSP; se a resposta já começou, o handler aborta sem escrever outro corpo.',
        'alertas': 'A mesma mensagem incerta associada a um flowjob é contada uma vez; trabalhos sem mensagem, envio sending há mais de 45 segundos e fila queued de recepção há mais de dois minutos continuam visíveis.',
        'sem_reenvio': 'Inspect e Ready não chamam Infobip/agenda/Ollama, não reenviam mensagens, não alteram estados de trabalhos e não publicam conhecimento.',
        'interface': 'Os campos de diagnóstico usados em HTML são escapados; renderOperationalHealth apresenta checagem local e não afirma que um WhatsApp foi entregue por essa checagem.',
        'limites': 'Os testes sintéticos sustentam checagem local e proteção de erros; não comprovam escrita do banco, integridade completa, VPS real, entrega WhatsApp ou alertas externos.'
    }
    report_path = 'docs/diagnostico-operacional-jev.json'
if args.deployment:
    files = ['tools/crm-release.py', 'tools/crm-backup.py', 'tests/test_crm_release.py',
             'src/Clinica.Crm/DeploymentCheck.cs', 'src/Clinica.Crm/Settings.cs', 'src/Clinica.Crm/ProductionSetup.cs',
             'src/Clinica.Crm/RecoveryGuard.cs', 'tests/Clinica.Crm.Tests/DeploymentCheckTests.cs', 'tests/Clinica.Crm.Tests/ProductionHttpTests.cs']
    state = {path: (root / path).read_text(encoding='utf-8') for path in files}
    content = (root / 'src/Clinica.Crm/Program.cs').read_text(encoding='utf-8')
    state['src/Clinica.Crm/Program.cs#startup'] = content[:content.index('app.Use(async (ctx, next) =>')]
    statements = {
        'pacote': 'pack aceita publicação .NET 8 sem apphost, rejeita arquivos privados/desconhecidos e configuração de segredos em appsettings; bibliotecas compiladas e assets vêm de publicação confiável, não têm análise semântica de dados embutidos.',
        'integridade': 'Manifesto prende commit, identidade, tamanhos e SHA-256 de todos os arquivos; stage exige hash do manifesto e rejeita mudança, falta, extra ou caminho inválido. Hash não prova autoria de uma origem desconhecida.',
        'caminhos': 'Origens/destinos e inventário recusam links, junctions, travessia, nomes de dispositivo e colisão por caixa; publicação usa destino novo e não sobrescreve versão existente.',
        'privados': 'Configuração, banco, chaves e contas ficam fora da instalação; seleção é vinculada aos caminhos persistentes, sem registrar credenciais ou conteúdo de pacientes no estado.',
        'reserva': 'run/select/stage compartilham reserva de implantação; select ainda mantém processo offline .NET com FileShare.None no lock do banco até concluir. Se a reserva de dados expira antes do commit, o estado selecionado não muda.',
        'preflight': 'Comandos offline exigem production, envios pausados, configuração válida, banco compatível, Jade observer e zero conhecimentos publicados; não constroem host, iniciam trabalhadores nem chamam serviços externos.',
        'novo_banco': 'Inicialização offline explícita pode criar banco em diretório vazio. Checagem offline não cria banco ausente. Em produção, RequireExisting valida sempre, mesmo se CRM_REQUIRE_EXISTING_DATABASE=false; início normal valida antes de construir Store.',
        'retomada': 'Troca exige banco sem mensagens sending/trabalhos processing; checagem de início permite trabalhos interrompidos para o fluxo existente de recuperação torná-los incertos, sem bloquear permanentemente reinícios.',
        'backup': 'Antes de publicar seleção/reversão, create_backup e verify_backup protegem cópia privada consistente de banco/anexos. Falha de backup, pré-validação ou gravação do ponteiro conserva seleção anterior.',
        'reversao': 'rollback escolhe aplicação anterior verificada e usa banco atual; não restaura backup antigo nem apaga mensagens/aprendizado criados depois da atualização. Versões exigem contrato crm-v1; mudanças de esquema precisam outro procedimento.',
        'rede': 'Controlador só aceita listeners 127.0.0.1 explícitos para proxy HTTPS; políticas do perfil continuam validadas. Serviço, proxy, firewall e HTTPS real ainda requerem infraestrutura externa.',
        'limites': 'Testes fornecidos são sintéticos; não comprovam implantação na VPS, SIGTERM/systemd real, permissão Linux, assinatura de distribuição ou entrega WhatsApp.'
    }
    report_path = 'docs/implantacao-crm-jev.json'
if args.selection:
    files = ['src/Clinica.Crm/wwwroot/workspace-tools.js', 'tests/workspace-tools.test.cjs', 'tests/reception-selection.test.cjs', 'tests/conversation-navigation.test.cjs']
    state = {path: (root / path).read_text(encoding='utf-8') for path in files}
    content = (root / 'src/Clinica.Crm/wwwroot/app.js').read_text(encoding='utf-8')
    state['app.js#remember'] = content.split('function remember(){', 1)[1].split('\n', 1)[0]
    for label, start, end in [
        ('list', 'function inboxSelection(', 'function renderDetail'),
        ('contacts', 'function renderContacts()', 'function renderPipeline'),
        ('quick', 'function renderQuick()', 'function renderConnections'),
        ('response', 'function serviceResponseMatches(', 'function serviceWaitBadge('),
        ('queue-counters', 'function renderServiceQueue()', "on('toggleHistorySearch'"),
        ('navigation', 'function resetInboxFilters()', "on('workspaceSearchDialog','keydown'")
    ]:
        i = content.index(start); j = content.index(end, i)
        state['app.js#'+label] = content[i:j]
    statements = {
        'selecao': 'A lista e o próximo atendimento usam a mesma seleção: busca, clínica, especialidade, fila, número, prioridade, apenas não lidas, necessidade de resposta e abas Meus/Encerrados.',
        'preservacao': 'Clicar em próximo apenas abre a conversa elegível, sem apagar busca, filtros e ordenação. O botão fica desabilitado se não houver próxima conversa sem responsável na seleção.',
        'contadores': 'Sem resposta e acima de 15 min contam só conversas abertas da seleção de busca/clínica/especialidade/fila/número/prioridade/não lidas/aba. Ignoram apenas o próprio filtro de resposta para que seus botões mantenham as contagens ao alterná-lo.',
        'elegibilidade': 'Avanço exclui encerradas, responsável definido, escolha de menu em andamento, IA atendendo e conversa atual. Abrir não assume nem envia mensagem automaticamente.',
        'telefone': 'Busca aceita telefone com DDD, espaços, parênteses e hífen somente usando campo phone/contato; palavras e números inexistentes continuam excluindo o resultado.',
        'termos': 'Busca ignora acentos/caixa e aceita termos em ordem diferente, mas exige todos os termos. Campos de clínica, especialidade e responsável são pesquisáveis na fila.',
        'escopo': 'Busca usa somente registros já carregados/autorizados, sem criar acesso remoto ou persistir a pesquisa; busca global vazia mostra navegação e não pacientes.',
        'rascunho': 'Avanço continua usando open/remember para separar rascunhos por conversa. Esta alteração não altera as permissões de envio, propriedade ou configuração observer da Jade.',
        'limites': 'Testes fornecidos são sintéticos; não comprovam equipe real, entrega oficial, segurança inteira da aplicação ou equivalência ampla ao Splitapp.'
    }
    report_path = 'docs/selecao-recepcao-jev.json'
if args.metrics:
    files = ['src/Clinica.Crm/ServiceMetrics.cs', 'src/Clinica.Crm/ServiceWorkflow.cs', 'src/Clinica.Crm/Models.cs',
             'src/Clinica.Crm/wwwroot/workspace-tools.js', 'tests/Clinica.Crm.Tests/ServiceMetricsTests.cs',
             'tests/Clinica.Crm.Tests/ServiceMetricsHttpTests.cs', 'tests/service-metrics.test.cjs']
    state = {path: (root/path).read_text(encoding='utf-8') for path in files}
    for path, start, end in [
        ('src/Clinica.Crm/Store.cs', '    private static List<Conversation> All', '    public Dictionary<string,int> ReadMarkers'),
        ('src/Clinica.Crm/Store.cs', '    public int Receive', '    public (Conversation Conversation, Message Message, bool Created) Reserve'),
        ('src/Clinica.Crm/Store.cs', '    public void Complete', None),
        ('src/Clinica.Crm/ClinicFlow.cs', '    static T? FlowRead', '    static List<ClinicFlowJob> FlowJobs'),
        ('src/Clinica.Crm/Program.cs', 'api.MapGet("/conversations"', 'api.MapPost("/conversations",'),
        ('src/Clinica.Crm/AiReception.cs', '    private bool ApplyHumanRequest', '// The model'),
        ('src/Clinica.Crm/AiAutomation.cs', '    void HandoffAi', '    internal static string ReceptionAnswerKey'),
        ('src/Clinica.Crm/ReceptionRouting.cs', '            c.Queue = option.Queue;', '            return true;'),
        ('src/Clinica.Crm/wwwroot/app.js', 'function responseTime(', '\nfunction renderContacts'),
        ('src/Clinica.Crm/wwwroot/app.js', 'function reportList(', '\nlet qualityData')
    ]:
        content = (root/path).read_text(encoding='utf-8'); i = content.index(start)
        state[path+'#'+start] = content[i:content.index(end,i)] if end else content[i:]
    statements = {
        'autoria': 'Primeira resposta exige saída com AgentId não vazio e diferente de automation, em accepted/delivered/seen/simulated; null, failed, uncertain e sending não contam.',
        'cronologia': 'Primeira resposta do ciclo é a primeira saída humana válida por At que não antecede a primeira entrada; mensagens iniciadas pela equipe antes da entrada não entram na medição.',
        'ciclos': 'Conclusões modernas e legadas dividem o histórico; reabrir não reaproveita resposta do ciclo anterior, não elimina métricas anteriores e não duplica uma conclusão legada cujo audit foi escrito logo após ClosedAt.',
        'fila_humana': 'Enquanto o menu está ativo e sem responsável, WaitingSince não mede espera humana. Escolha, pedido humano ou tomada durante automação registra início observado; assumir depois do encaminhamento não reinicia o relógio.',
        'espera': 'Nova entrada enquanto já há espera não reinicia o relógio; resposta humana válida o libera. Um histórico legado sem relógio também não perde a espera anterior ao receber outra entrada.',
        'incerteza': 'Histórico sem relógio registrado tem ReceptionResponseSeconds null e fica fora da média. PatientResponseSeconds pode continuar disponível, calculado desde a entrada, sem fabricar um encaminhamento antigo.',
        'transferencia': 'Responsável do ciclo e FirstReplyAgentId são campos distintos; transferência não atribui a primeira resposta ao novo responsável. Tabela calcula médias pela autoria real da resposta.',
        'fila_historica': 'Nova conclusão conserva fila e dono em snapshot; fechamento legado sem snapshot não toma a fila atual como a histórica. Filtro por fila exclui registros históricos sem fila conhecida.',
        'recibos': 'Métricas são recalculadas a partir dos estados das mensagens; recibo tardio pode atualizar o ciclo original, sem transformar a saída em resposta do ciclo reaberto.',
        'persistencia': 'Relógios e snapshots são workspace/service-clock, lidos em List/Get; Conversation os ignora no JSON. Reescrever só o JSON da conversa, como numa aplicação antiga, não apaga esses registros separados.',
        'periodo': 'Relatórios filtram StartedAt de cada ciclo pela data de Brasília, independentemente do fuso do navegador; datas invertidas dão seleção vazia e aviso.',
        'csv': 'CSV e tela usam reportList comum; exportação inclui ciclo, fila, responsável, autoria da resposta, estado do envio e os dois tempos. csvCell continua escapando campos potencialmente interpretados como fórmula.',
        'painel': 'Maior espera usa waitingSince e não lastIncoming; menus/IA não são contados como sem responsável disponíveis à recepção no painel.',
        'limites': 'Medição é tempo corrido e estado de envio; não desconta expediente nem comprova entrega final, resolução, produtividade individual ampla, produção homologada ou equivalência completa ao concorrente.'
    }
    report_path = 'docs/indicadores-recepcao-jev.json'
if args.reception_operations:
    files = ['src/Clinica.Crm/ReceptionOperations.cs',
             'tests/Clinica.Crm.Tests/ReceptionCapacityTests.cs','tests/Clinica.Crm.Tests/ReceptionHoursTests.cs',
             'tests/Clinica.Crm.Tests/ReceptionOperationsHttpTests.cs','tests/reception-operations.test.cjs']
    state = {path: (root/path).read_text(encoding='utf-8') for path in files}
    for path,start,end in [
        ('src/Clinica.Crm/WorkspaceStore.cs','public abstract class WorkspaceItem','public sealed class ContactCard'),
        ('src/Clinica.Crm/WorkspaceStore.cs','public sealed class TeamProfile','    SqliteConnection Open'),
        ('src/Clinica.Crm/WorkspaceStore.cs','    T Save<T>',None),
        ('src/Clinica.Crm/Store.cs','    private T Write','    public Dictionary<string,int> ReadMarkers'),
        ('src/Clinica.Crm/Store.cs','    public Conversation Start','    public static readonly string[] Stages'),
        ('src/Clinica.Crm/Store.cs','    public int Receive','    public void Complete'),
        ('src/Clinica.Crm/AiReception.cs','    private bool ApplyHumanRequest','// The model'),
        ('src/Clinica.Crm/AiAutomation.cs','    internal static string AutomaticHandoffMessage','    bool ApplyAutomaticIncoming'),
        ('src/Clinica.Crm/ReceptionRouting.cs','    ClinicFlowJob ShowReceptionMenu',None),
        ('src/Clinica.Crm/ClinicFlow.cs','public sealed class ClinicFlowJob','public sealed record PendingMenu'),
        ('src/Clinica.Crm/ClinicFlow.cs','    static T? FlowRead','    static List<ClinicFlowJob> FlowJobs'),
        ('src/Clinica.Crm/ClinicFlow.cs','    public ClinicFlowJob? TakeFlowJob','    public void DecisionApplied'),
        ('src/Clinica.Crm/ReceptionFlowWorker.cs','    async Task SendJob','public sealed partial class Store'),
        ('src/Clinica.Crm/Program.cs','api.MapGet("/workspace"','api.MapGet("/quality"'),
        ('src/Clinica.Crm/Program.cs','api.MapGet("/clinic"','api.MapPost("/clinic/config"'),
        ('src/Clinica.Crm/wwwroot/app.js','function teamLoad(', 'function reportList('),
        ('src/Clinica.Crm/wwwroot/app.js','const receptionDays=', 'function renderClinicContact('),
        ('src/Clinica.Crm/wwwroot/index.html','<form id="receptionHoursForm"','<form id="clinicFlowForm"'),
        ('src/Clinica.Crm/wwwroot/index.html','<dialog id="teamDialog"','<dialog id="qualityDialog"')
    ]:
        content=(root/path).read_text(encoding='utf-8');i=content.index(start)
        state[path+'#'+start]=content[i:content.index(end,i)] if end else content[i:]
    app=(root/'src/Clinica.Crm/wwwroot/app.js').read_text(encoding='utf-8')
    guard_starts = ('setInterval(async()', "window.addEventListener('beforeunload'", 'let clinicData=',
                    'function clearClinic(', "submit('teamForm'", "$('settingsSaveHint').hidden=",
                    "document.querySelector('.settings-body').addEventListener('input'")
    state['interface-session-guards']='\n'.join(line for line in app.splitlines() if line.lstrip().startswith(guard_starts))
    statements = {
        'capacidade_atomica':'Atribuições leem perfil e carga global dentro da transação SQLite imediata; duas conexões concorrendo pela última vaga não ultrapassam o limite.',
        'distribuicao':'Regras balanceadas, regra com pessoa fixa e destino do menu usam disponibilidade, fila, capacidade e expediente. Sem elegível, o atendimento conserva a fila e fica sem responsável.',
        'manual':'Claim, TakeHuman, criação nova, reabertura e transferência para outra pessoa respeitam limite. A pausa e o expediente não impedem tomada manual, mas a capacidade continua aplicada.',
        'continuidade':'Diminuir limite não remove atendimentos existentes nem bloqueia respostas do dono. TakeHuman na própria conversa e transferência mantendo o dono não contam como nova vaga.',
        'liberacao':'Concluir ou transferir para a fila remove a conversa da carga aberta; conversas fechadas não ocupam vaga. Zero é sem limite e limites fora de 0 a 200 são rejeitados.',
        'acesso':'Administrador altera limites; atendente recebe apenas sua carga global na API, e gestão pode consultar a equipe. UI identifica carga de outra pessoa sem autorização como volume visível, sem inventar limite atingido.',
        'administradores':'Permissão para alterar equipe e preservação de pelo menos um administrador são verificadas na mesma transação da atualização; duas edições concorrentes não podem remover todos.',
        'sem_presumir':'Expediente vem desligado com intervalos vazios; não presume horário real da clínica. Apenas gestão grava, com controle de versão e auditoria, em configuração separada do menu.',
        'calendario':'Horário de Brasília, início inclusivo e fim exclusivo, pausa de almoço e datas fechadas. Sobreposições, intervalos inválidos e calendário ativado sem intervalo são rejeitados.',
        'fora_expediente':'Menu fora do expediente usa mensagem cadastrada, conserva escolhas, assunto e fila; não aciona modelo para responder. Distribuição automática espera, mas a equipe pode continuar manualmente.',
        'aviso_atual':'Menu/aviso com verificação de expediente tem versão e situação registrados. Mudança antes de TakeFlowJob ou ReserveFlowMessage impede enviar aviso antigo; menu obsoleto retorna à fila humana.',
        'duplicidade':'Entrada repetida não cria outro aviso. Pedido HUMANO não repete aviso fora do expediente enviado desde a última resposta humana ou conclusão, mesmo após submenus/encaminhamento. Nova participação humana permite nova confirmação. Mensagem com mais de 24h não recebe novo aviso fora do expediente.',
        'urgencia':'Mensagem existente de possível emergência não é substituída pelo aviso de expediente; preserva o encaminhamento e a instrução já existente.',
        'rascunho':'Atualização preserva rascunho de expediente e sua versão, ainda atualizando a situação observada. Guardas de recarga/saída e limpeza de sessão incluem o novo rascunho.',
        'limites':'Esta etapa mede carga aberta e configura expediente, não mede presença online, não redistribui automaticamente a fila antiga, não ajusta indicadores de tempo corrido ao expediente, nem homologa produção/equipe/entrega oficial.'
    }
    report_path='docs/capacidade-expediente-jev.json'
if args.business_metrics:
    files = ['src/Clinica.Crm/ReceptionCalendar.cs','src/Clinica.Crm/ServiceMetrics.cs','src/Clinica.Crm/AccessPolicy.cs',
             'src/Clinica.Crm/ReceptionOperations.cs','src/Clinica.Crm/wwwroot/workspace-tools.js',
             'tests/Clinica.Crm.Tests/ReceptionCalendarTests.cs','tests/Clinica.Crm.Tests/ServiceMetricsHttpTests.cs',
             'tests/service-metrics.test.cjs','tests/business-wait.test.cjs']
    state = {path: (root/path).read_text(encoding='utf-8') for path in files}
    for path,start,end in [
        ('src/Clinica.Crm/Store.cs','    public Store(','    private static List<Conversation> All'),
        ('src/Clinica.Crm/ServiceWorkflow.cs','    public static DateTimeOffset? WaitingSince','    public Conversation CloseService'),
        ('src/Clinica.Crm/Program.cs','api.MapGet("/conversations"','api.MapPost("/conversations",'),
        ('src/Clinica.Crm/wwwroot/app.js','function reportList(','document.addEventListener(\'visibilitychange\''),
        ('src/Clinica.Crm/wwwroot/app.js','function serviceResponseMatches(','function renderServiceQueue('),
        ('src/Clinica.Crm/wwwroot/index.html','<section id="page-reports"','</section>')
    ]:
        content=(root/path).read_text(encoding='utf-8');i=content.index(start)
        state[path+'#'+start]=content[i:content.index(end,i)]
    statements = {
        'historico':'Inicialização registra uma linha de base a partir de agora. Saves válidos preservam revisões e registram a nova versão no mesmo banco, sem dados de pacientes; não presumem o calendário anterior à observação.',
        'calendario':'Interseção em Brasília desconta noite, fim de semana, almoço e datas fechadas; preserva segundos parciais e fim 1440. O caminho semanal rápido só é usado sem regras de mudança de horário sobrepostas ao período.',
        'mudancas':'Cada revisão vale a partir de From, com desempate por versão. Espera atravessando mudança soma trechos de cada calendário; novo save não aplica os novos intervalos a períodos anteriores.',
        'incerteza':'Sem cobertura inicial, com período Known=false ou calendário desligado em qualquer trecho, a medição em expediente é null. Não mostra medição parcial como completa nem transforma ausência em zero.',
        'reversao':'Mudança de configuração por código antigo sem revisão correspondente invalida conservadoramente o último período não limitado. Reinício marca essa incerteza e começa nova cobertura observada; não inventa a data da mudança perdida.',
        'transacao':'Validação de versão de expediente, configuração e sua revisão são escritas na mesma transação imediata. Save recusado não adiciona revisão; duas edições com a mesma versão deixam um sucesso e uma recusa.',
        'resposta':'Medição por ciclo mantém autoria, tempo corrido e tempo desde a entrada; expediente só é medido com início de fila conhecido e primeira saída humana válida. Não atribui primeira resposta a quem recebeu transferência.',
        'espera':'Menu/IA sem espera humana e histórico sem relógio de fila não ganham espera em expediente. A API lê calendário/configuração/conversas na mesma transação de leitura e retorna contagem/instante de medição sem armazenamento de revisões; a seleção continua filtrada pelo perfil autorizado, lido uma vez para o lote.',
        'interface':'Escolher medição muda médias/legendas, conserva filtros, volumes e autoria; amostra desconhecida fica fora da média, mas zero validamente medido entra. Filtro de 15 min em expediente usa a contagem retornada pelo servidor.',
        'csv':'CSV usa seleção comum e conserva tempos corrido/desde entrada; acrescenta expediente, diferenciando zero de null e preservando escape de fórmulas. Não altera o conteúdo conforme a escolha de média.',
        'limites':'Esta etapa entrega medição em calendário global registrado e alerta de 15 min, não prova escala individual, presença, entrega WhatsApp, resolução, acordo de SLA real, VPS pronta ou homologação de produção.'
    }
    report_path='docs/indicadores-expediente-jev.json'
if args.patient_context:
    files=['src/Clinica.Crm/PatientContext.cs','src/Clinica.Crm/AccessPolicy.cs',
           'tests/Clinica.Crm.Tests/PatientSelectionTests.cs','tests/Clinica.Crm.Tests/AccessHttpTests.cs',
           'tests/patient-context.test.cjs']
    state={path:(root/path).read_text(encoding='utf-8') for path in files}
    for path,start,end in [
        ('src/Clinica.Crm/Store.cs','    private SqliteConnection Open()', '    public Dictionary<string,int> ReadMarkers'),
        ('src/Clinica.Crm/ClinicFlow.cs','    static T? FlowRead', '    public void SyncClinic'),
        ('src/Clinica.Crm/RecallFlow.cs','    public RecallConfig RecallConfig()', '    public void PlanRecall'),
        ('src/Clinica.Crm/Program.cs','api.AddEndpointFilter', 'api.MapPost("/logout"'),
        ('src/Clinica.Crm/Program.cs','api.MapGet("/clinic"', 'api.MapGet("/recall"'),
        ('src/Clinica.Crm/wwwroot/app.js','// Clinic context:', 'function prepareClinicConversation(')
    ]:
        content=(root/path).read_text(encoding='utf-8');i=content.index(start)
        state[path+'#'+start]=content[i:content.index(end,i)]
    statements={
        'separacao':'Mais de um paciente associado ao telefone sem patientId selecionado retorna apenas candidatos por nome/ID, tarefas do atendimento e indicadores de sincronização; consultas, recalls e atividade individual ficam vazios, sem misturá-los.',
        'selecao':'ID não positivo é recusado e seleção de paciente que não consta na agenda/recall do telefone atual produz 404. A associação é reavaliada a cada leitura; não usa ID global para contornar o telefone.',
        'permissoes':'GET exige sessão e passa pelo filtro de acesso da conversa. PatientContext também confere o perfil atual com a conversa lida; a seleção não amplia o acesso à fila, e tarefas continuam restritas por AccessPolicy.',
        'identidade':'Pacientes são agrupados pelo ID, incluindo candidatos só do recall; uma única pessoa associada mantém a consulta existente. Seleção não grava identidade verificada nem troca responsável, especialidade ou atendimento.',
        'historico':'Consultas e recalls são filtrados pelo paciente selecionado. Atividade precisa ter vínculo explícito desse paciente por Appointment, Recall ou RecallNotice; origem desconhecida e outro paciente ficam de fora.',
        'leitura':'Conversa, agenda, recall, configurações, prévia de recall e trabalhos são lidos numa única transação SQLite de leitura, impedindo combinar duas versões de uma atualização atômica de agenda/recall.',
        'projecao':'ContextAppointment omite Phone, Revision e SpecialtyCode; ContextRecall omite Key, CaseId, Revision, Phone e Consent. A agenda geral usa ReceptionAppointment sem PatientId/Revision, conservando telefone para abrir o atendimento. Contratos privados da ponte continuam disponíveis internamente.',
        'interface':'Painel oferece seleção por nome/ID, explica associação por telefone e mostra aviso quando compartilhado. Troca faz nova leitura, atualização preserva escolha e fechar descarta a seleção; resposta atrasada não troca a conversa/paciente ou reabre o painel.',
        'sem_mutacao':'Consultar ou selecionar contexto usa GET e não chama comandos da agenda, envio, publicação de aprendizado nem alteração da conversa. Os botões de acompanhamento existentes preparam um rascunho de tarefa para a equipe revisar.',
        'limites':'Separação do painel é um controle de uso para recepção, não prova identidade civil, autorização do interlocutor, restrição por prontuário, entrega oficial WhatsApp, equipe real, VPS ou homologação de produção.'
    }
    report_path='docs/contexto-paciente-jev.json'
if args.presence:
    files=['src/Clinica.Crm/ReceptionSessions.cs','src/Clinica.Crm/ReceptionOperations.cs',
           'src/Clinica.Crm/wwwroot/reception-presence.js','tests/Clinica.Crm.Tests/ReceptionPresenceTests.cs',
           'tests/Clinica.Crm.Tests/ReceptionPresenceHttpTests.cs','tests/reception-presence.test.cjs',
           'tests/reception-operations.test.cjs']
    state={path:(root/path).read_text(encoding='utf-8') for path in files}
    for path,start,end in [
        ('src/Clinica.Crm/Store.cs','    public Store(', '    private T Write<T>'),
        ('src/Clinica.Crm/Program.cs','var builder =', 'builder.Services.AddAuthentication'),
        ('src/Clinica.Crm/Store.cs','    private T Write<T>','    private static List<Conversation> All'),
        ('src/Clinica.Crm/Store.cs','    private void Route','    public Conversation Change'),
        ('src/Clinica.Crm/Program.cs','builder.Services.AddAuthentication','builder.Services.AddAntiforgery'),
        ('src/Clinica.Crm/Program.cs','using var installationLock','if (settings.Production) app.UseForwardedHeaders'),
        ('src/Clinica.Crm/Program.cs','app.MapPost("/api/login"','api.MapGet("/conversations"'),
        ('src/Clinica.Crm/wwwroot/app.js','async function api(','async function run('),
        ('src/Clinica.Crm/wwwroot/app.js','async function boot(','function refresh('),
        ('tests/Clinica.Crm.Tests/ProductionHttpTests.cs','    [Fact] public async Task ProductionLoginUsesSecureCookie', '    [Theory]'),
        ('src/Clinica.Crm/wwwroot/app.js','function renderOperation()',"on('onlyUnread'"),
        ('src/Clinica.Crm/wwwroot/app.js','function teamLoad(',"submit('teamForm'"),
        ('tools/crm-backup.py','def quarantine(','def restore_backup('),
        ('tests/test_crm_backup.py','    def test_restore_revokes_old_login','    def test_roundtrip')
    ]:
        content=(root/path).read_text(encoding='utf-8');i=content.index(start)
        state[path+'#'+start]=content[i:content.index(end,i+len(start))]
    state['src/Clinica.Crm/ReceptionRouting.cs']=(root/'src/Clinica.Crm/ReceptionRouting.cs').read_text(encoding='utf-8')
    app=(root/'src/Clinica.Crm/wwwroot/app.js').read_text(encoding='utf-8')
    state['app.js#logout'] = next(line for line in app.splitlines() if line.startswith("on('logout'"))
    state['app.js#visibilitychange'] = next(line for line in app.splitlines() if line.startswith("document.addEventListener('visibilitychange'"))
    statements={
        'sessao':'Login inclui ID aleatório gerado pelo servidor em cookie protegido. Autenticação exige registro correspondente, ator e validade, além de agente configurado; cookie sem sessão válida é recusado.',
        'sinal':'Login e GET não provam presença nem renovam SeenAt. POST autenticado e com antiforgery usa somente ID do cookie e hora do servidor; ConnectedActors exige validade e sinal no intervalo [agora-120 segundos exclusivo, agora inclusivo].',
        'distribuicao':'Regras balanced/fixed e destinos do menu consultam EligibleTeam dentro da transação de escrita do Store. Precisam disponibilidade manual, sessão recente, fila, expediente e capacidade. Quem estiver offline fica fora de novas atribuições automáticas.',
        'saida':'Logout remove somente a sessão autenticada. Touch relê a sessão dentro da transação imediata e não recria sessão ausente; portanto heartbeat concorrente/tardio não revive sessão encerrada.',
        'multiplas':'Conexão do ator é a união dos sinais de suas sessões válidas. Sair de um login não encerra outro login independente da mesma conta; expirar um sinal não derruba outro sinal recente.',
        'pausa':'Heartbeat não salva TeamProfile nem altera versões/disponibilidade manual. Conexão recuperada não desfaz pausa; capacidade e conversa já atribuída permanecem sob os controles existentes.',
        'reinicio':'Depois do bloqueio exclusivo da instalação e antes de aceitar solicitações, ResetPresence limpa sinais anteriores e sessões expiradas. Autenticação válida pode sobreviver, mas novas atribuições precisam sinal recebido depois do reinício.',
        'restauracao':'Quarantine remove reception-session da cópia restaurada na mesma transação de isolamento; não pode reviver cookie anterior ao logout. Referências de aprendizado são preservadas.',
        'interface':'Tracker envia imediatamente ao iniciar e a cada 25 segundos, com intervalo independente de diálogos/upload e limite de rede de 10 segundos. Usa relógio monotônico local para expirar o indicador; rede/retorno à aba permitem nova confirmação.',
        'sessao_interface':'Parar ou trocar sessão incrementa geração e aborta requisição. Confirmação atrasada de outra geração não muda a sessão atual. API 401 e logout param o tracker; pause manual permanece um controle separado.',
        'projecao':'TeamConnections devolve somente ID conhecido e Connected; não expõe ID de autenticação, cookie, IP, horário de atividade ou dados de pacientes.',
        'limites':'Fechar navegador é detectado por expiração em até 120 segundos e não instantaneamente. Não transfere automaticamente conversas já assumidas, não prova presença física/equipe real, agenda clínica, turnos individuais, WhatsApp ou homologação de produção.'
    }
    report_path='docs/presenca-recepcao-jev.json'
if args.handoffs:
    files=['src/Clinica.Crm/ReceptionHandoffs.cs','src/Clinica.Crm/ReceptionSessions.cs',
           'src/Clinica.Crm/ReceptionOperations.cs','src/Clinica.Crm/Operations.cs',
           'tests/Clinica.Crm.Tests/ReceptionHandoffTests.cs','tests/Clinica.Crm.Tests/ReceptionHandoffHttpTests.cs',
           'tests/reception-handoffs.test.cjs']
    state={path:(root/path).read_text(encoding='utf-8') for path in files}
    for path,start,end in [
        ('src/Clinica.Crm/Store.cs','    private T Write<T>','    public List<Conversation> List'),
        ('src/Clinica.Crm/Store.cs','    private static void Check','    public Conversation Change'),
        ('src/Clinica.Crm/Store.cs','    public (Conversation Conversation, Message Message, bool Created) Reserve','    public void Complete'),
        ('src/Clinica.Crm/ReceptionFlowWorker.cs','    private bool FlowMessageInFlight','    public List<ClinicFlowJob> PendingReceptionJobs'),
        ('src/Clinica.Crm/AiReception.cs','    private static void CancelReceptionAutomation','    public Conversation TakeHuman'),
        ('src/Clinica.Crm/AiAutomation.cs','    static void CancelAi','    static void AddAiHandoffContext'),
        ('src/Clinica.Crm/Program.cs','var api =','api.MapGet("/conversations"'),
        ('src/Clinica.Crm/Program.cs','api.MapGet("/operations"','api.MapPost("/clinic/jobs/'),
        ('src/Clinica.Crm/wwwroot/app.js','let transferContextId=',"\nsubmit('replyForm'"),
        ('src/Clinica.Crm/wwwroot/app.js','function renderOperations()','function renderOperationalHealth(')
    ]:
        content=(root/path).read_text(encoding='utf-8');i=content.index(start)
        state[path+'#'+start]=content[i:content.index(end,i+len(start))]
    program=(root/'src/Clinica.Crm/Program.cs').read_text(encoding='utf-8')
    state['Program.cs#reassign-route']=next(line for line in program.splitlines() if '/reassign"' in line)
    app=(root/'src/Clinica.Crm/wwwroot/app.js').read_text(encoding='utf-8')
    state['app.js#reassign-visible']=app[app.index('function renderDetail()'):app.index('\n',app.index('function renderDetail()'))]
    statements={
        'gestao':'Reassign exige administrador ou supervisor atual antes de ler a conversa. Perfis são relidos na mesma transação SQLite imediata da gravação; atendente ou ator ausente não consegue reorganizar nem sua própria conversa por esse comando.',
        'versao':'Versão divergente, atendimento encerrado ou sem responsável recusa a reorganização. Duas escritas concorrentes com a mesma versão não sobrescrevem uma à outra; a transação rejeitada não adiciona notas.',
        'destino':'Fila deve existir e destino configurado deve pertencer a ela. Capacidade total é conferida sob o mesmo bloqueio de escrita. Duas atribuições não ultrapassam a última vaga; escolha manual não exige sinal ou disponibilidade automática.',
        'contexto':'Reorganização exige contexto de 5 a 2000 caracteres e recusa destino idêntico. Nota recebe ator gestor e auditoria conserva origem com responsável anterior real, sem fingir autoria do atendente anterior.',
        'envio':'Mensagem sending ou trabalho de envio processing, mesmo ainda sem mensagem reservada, bloqueia reorganização. Uma resposta nova do proprietário anterior é recusada depois da mudança; não reenvia mensagem incerta nem invoca o provedor.',
        'preservacao':'Reorganizar mantém mensagens, autoria, relógios de espera, datas de tomada, resoluções e aprendizados. Cancela automações de recepção/IA pendentes e define controle humano ou espera na fila, sem publicar contexto interno ou enviar notificação externa.',
        'painel':'Operação exige gestão no HTTP. Painel identifica apenas conversas abertas atribuídas a responsável sem sessão com sinal recente, inclui total integral e no máximo 100 itens com ID, versão, nome, fila e ator; não devolve cookies, IDs de autenticação, telefone ou textos das mensagens nesse novo campo.',
        'interface':'Gestor em conversa de outra pessoa vê Reorganizar e abre diálogo com nome e responsável atual. Comando conserva ID e versão capturados, não troca a conversa atualmente aberta depois de navegar e conserva contexto em conflito; responsável próprio usa a transferência existente.',
        'situacao':'Destinos exibem conexão recente, pausa e capacidade conhecida. Transferência direta é decisão manual, não distribuição automática. Texto explica devolução à fila e ausência de envio ao paciente; painel escapa valores interpolados.',
        'limites':'Sinal comprova comunicação recente de navegador, não plantão individual ou presença física. Desconexão não redistribui sozinha, lista limitada informa total. Testes são fictícios e não comprovam operação da equipe, WhatsApp, agenda clínica, VPS ou homologação de produção.'
    }
    report_path='docs/passagem-recepcao-jev.json'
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
(root / report_path).write_text(json.dumps(report, ensure_ascii=False, indent=2), encoding='utf-8')
print(json.dumps({'model': report['model'], 'answers': report['answers']}, ensure_ascii=False))
