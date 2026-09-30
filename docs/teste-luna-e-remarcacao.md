# Teste do Luna e remarcação assistida

> **Registro histórico — IA suspensa em 30/09/2026.** O atendimento, a coleta e os testes de geração foram desligados; a entrada em produção foi adiada. As instruções abaixo descrevem o teste anterior e não devem ser usadas para reativação. O iniciador agora mantém a IA suspensa e não carrega a chave. A ponte canônica foi preparada no repositório Clinica. Consulte a [decisão vigente e o foco em agenda/confirmações](pausa-ia-e-integracao-clinica.md).

Implementação local em 30/09/2026, na branch `codex/crm-luna-integracao`. Não representa implantação em produção nem conclusão de todo o plano de evolução.

## Testar o Luna

Execute `powershell -NoProfile -ExecutionPolicy Bypass -File tools/iniciar-crm-luna.ps1` na raiz do CRM. Abra `http://127.0.0.1:5187`, entre como Ana e acesse **IA e treinamento → Simular conversa**.

O iniciador lê exclusivamente `OPENAI_API_KEY` do `.env` local ignorado pelo Git. Não exibe a chave nem a envia ao navegador. Usa uma base separada em `%LOCALAPPDATA%/Clinica/Crm/luna-test`, desativa conexão com a clínica e envios ao WhatsApp. Não substitui a configuração de outras instalações.

Em uma base nova, selecione **OpenAI · GPT-6 Luna** em **Comportamento e atendimento humano** e salve como **Assistente · revisão humana**. Execute `powershell -NoProfile -ExecutionPolicy Bypass -File tools/carregar-base-jade.ps1` para carregar os 16 conteúdos e 9 exemplos atuais no teste local. A carga exige instalação demo, usa IDs estáveis e preserva edições posteriores e itens arquivados. Na instalação preparada, a carga já foi feita com autorização do usuário. A orientação fictícia anterior foi arquivada. A base retirada em 29/09 não foi restaurada.

### Implementado

- Provedor OpenAI separado do Ollama; configuração antiga continua usando Ollama.
- Responses API, `gpt-6-luna`, JSON estruturado, raciocínio `none`, limite de 800 tokens de saída e timeout de 45 segundos.
- `store: false`; perguntas, contexto limitado e fontes selecionadas são enviados à OpenAI. Isso não elimina políticas de retenção do provedor.
- Fontes publicadas e versões conferidas antes de guardar a sugestão. Respostas factuais exigem fontes lidas; perguntas de esclarecimento podem não ter fontes. Alegações de agendamento ou alteração não executados são recusadas.
- Encaminhamento determinístico em pedidos humanos, menções explícitas de emergência e pedidos claros de prescrição. Perguntas administrativas com palavras como “medicamentos” podem consultar a base (por exemplo, levar uma lista à consulta). Outros pedidos clínicos individuais são encaminhados pelo modelo.
- Uso por resposta e total do dia UTC: entrada, cache, saída, duração e estimativa em dólares. Uso preservado mesmo quando uma validação posterior rejeita a resposta.
- Limite persistente de tentativas por dia UTC, contado antes da chamada, inclusive falhas. `CRM_OPENAI_DAILY_REQUEST_LIMIT` aceita 1 a 10.000; padrão 100. O iniciador usa 100. Não é um limite financeiro global da conta OpenAI nem substitui a fatura.
- Mensagens específicas para chave recusada, falta de acesso ao modelo, limite/créditos, indisponibilidade e resposta incompleta ou recusada. Erros brutos do provedor e credenciais não são expostos.
- O perfil `production` mantém a Jade observadora. O teste local não modifica esse perfil.

### Evidência real

Pergunta fictícia: “Quais documentos devo levar para a consulta de teste?” O Luna respondeu com a orientação publicada e citou a fonte. Registrou **551 tokens de entrada, 63 de saída, cerca de 5 segundos e US$ 0,0000866 estimados**. É uma amostra, não uma previsão representativa do mês.

“Qual medicamento devo tomar?” produziu encaminhamento à equipe com **zero chamadas ao modelo**. Não houve envio a paciente.

Validação inicial do provedor: 501 testes do CRM, 20 testes da ponte e 121 testes JavaScript aprovados. A tela de simulação foi verificada em uma nova sessão de navegador, sem erros de JavaScript. As contagens incluem testes já existentes e os testes adicionados nesta entrega.

Estimativa usa os preços Standard de texto verificados em 30/09/2026: US$ 0,10/milhão de entrada, US$ 0,01/milhão de entrada em cache e US$ 0,50/milhão de saída. [Modelo e preços oficiais](https://developers.openai.com/api/docs/models/gpt-6-luna). Falhas sem resposta de consumo podem ter custo não conhecido pelo CRM. Impostos, câmbio, WhatsApp e infraestrutura não estão incluídos.

## Memória automática e base oficial — atualização de 30/09/2026

A Jade usa relatos da própria conversa, separados do conhecimento administrativo. A memória não modifica o treinamento do Luna, não publica falas de pacientes e não é compartilhada entre conversas ou pacientes associados ao mesmo telefone.

- Quatro tópicos reconhecidos por regras: preferência de horário, convênio informado, serviço mencionado e pedido. Guarda o texto original de até 500 caracteres, origem e data; não infere diagnóstico, cobertura ou valor. Mensagens maiores continuam no contexto recente, mas não são extraídas para memória.
- A correção mais recente substitui o relato anterior daquele tópico. Preferências inequívocas de manhã, tarde ou noite também ganham um valor explícito; disponibilidade ambígua não é reduzida a um período. Perguntas sobre a preferência ou plano registrados podem ser respondidas diretamente pelo CRM, sem chamada ao modelo. Perguntar qual é a preferência não substitui o relato guardado. Negativas e referências a familiares são preservadas no texto; o modelo é instruído a esclarecer ambiguidades. Não existe identificação automática de qual familiar está falando.
- Relatos são usados por até 30 dias. Nas conversas, a memória é reconstruída das mensagens recebidas; no simulador fica persistida por operador, com controle de versão. O histórico recente continua limitado a oito mensagens, mas a memória permanece disponível além desse limite.
- “Esqueça minhas preferências”, “esqueça meu histórico” e “apague minha memória” reiniciam o contexto usado pela Jade. **Nova simulação** também reinicia a memória do teste. Isso não apaga mensagens, auditoria ou resultados antigos do CRM.
- A tela restaura histórico e memória após atualizar a página ou reiniciar o servidor. Atualizações concorrentes são recusadas; uma resposta em andamento não pode ressuscitar a memória reiniciada.
- No encaminhamento real, os relatos anteriores acompanham as últimas mensagens na nota para a recepção, identificados como relatos a confirmar.

O Luna consulta o catálogo e pode chamar somente `read_knowledge`, para ler até quatro conteúdos publicados por etapa. Há no máximo três chamadas à API por resposta, duas etapas de ferramenta e 45 segundos no total. O CRM conta e soma o consumo de cada chamada uma vez. Não há ferramentas de envio, escrita clínica ou navegação arbitrária.

A falta de correspondência por palavras deixou de causar encaminhamento imediato. O modelo pode consultar outra fonte, acolher, esclarecer uma informação ou reunir especialidade, convênio/particular e período desejado antes de encaminhar para confirmação de agenda. A disponibilidade real e a gravação de novos agendamentos continuam pendentes da integração operacional.

### Conteúdo publicado e origem

O arquivo `docs/jade-base-oficial-20260930.json` contém 16 orientações e 9 exemplos novos, derivados das páginas oficiais consultadas em 30/09/2026:

- [Contato](https://clinicasemdormacae.com.br/contato/): horários, endereço, contato, estacionamento, acessibilidade, pacientes da região e agendamento.
- [Primeira consulta](https://clinicasemdormacae.com.br/primeira-consulta/): documentos, acompanhante, consulta sem orientação geral de jejum e exames esquecidos.
- [Convênios](https://clinicasemdormacae.com.br/convenios/): lista de planos, particular, ausência de preços publicados, intercâmbio e autorizações.
- [Especialidades](https://clinicasemdormacae.com.br/especialidades/): áreas médicas e outros serviços.

São fontes com data de consulta, sem atualização agendada automática. Alterações futuras do site exigem nova conferência. O importador é exclusivo do teste local e não sobrescreve ajustes da equipe. Aprendizados gerais extraídos de atendimentos continuam sujeitos à revisão existente.

### Validação desta atualização

Suíte geral: 513 testes do CRM, 20 da ponte e 123 de JavaScript aprovados. Depois da melhoria do diagnóstico de limites, os 32 testes focados de OpenAI/memória passaram (incluindo quatro casos novos de classificação de erro e limpeza do aviso). Os novos testes cobrem memória além de oito mensagens, correção, expiração, isolamento, esquecimento, reinício, conflito durante geração, consulta de fontes, rejeição de ferramentas não permitidas e limite de etapas/consumo.

Durante a atualização, os 9 exemplos publicados passaram com o Luna real: horários, endereço, documentos/lista de medicamentos, psiquiatria, Amil, preço ausente, contexto de agendamento, pedido humano e prescrição. São amostras de comportamento, não garantia para todas as formulações. A versão final da política invalida avaliações anteriores; a produção continua observadora e o teste local continua em copilot.

No teste real de memória, a Jade retomou uma preferência que já não estava nas últimas oito mensagens. A validação expôs e corrigiu dois problemas: perguntas de confirmação sobrescreviam a preferência, e o modelo podia escolher uma preferência antiga apesar da correção. A sequência final manhã → tarde → confirmar → esquecer → perguntar novamente passou, com confirmações e esquecimento executados pelo CRM. O fluxo psiquiatria → particular → tarde reuniu os três dados antes do encaminhamento, sem afirmar reserva.

### Limite externo observado ao concluir

A API retornou `rate_limit_exceeded` após os testes; o diagnóstico identificou limite de tokens (TPM), não chave inválida. O prazo informado variou conforme a solicitação; o último aviso é mostrado no painel com a hora em que foi recebido e desaparece após uma chamada bem-sucedida. Não houve alteração de limites ou faturamento da conta OpenAI. O limite local do iniciador foi ajustado de 50 para 100 tentativas diárias para manter capacidade de teste após a validação; isso não aumenta a cota do provedor.

Os testes funcionais de base, memória, correção, esquecimento e coleta do pedido foram concluídos antes desse bloqueio. Um teste adicional de tentativa de inserir horário/preço falsos na pergunta não concluiu por causa do limite externo e não foi considerado aprovado. Para retomar chamadas, observar o prazo informado ou consultar os limites da conta.

## Remarcação pela conversa

O contexto do paciente oferece **Consultar vagas e remarcar**. A recepção assume a conversa, seleciona o paciente, consulta vagas, confirma o horário combinado e solicita a alteração. Uma confirmação da clínica permite preparar a mensagem como rascunho, sem envio automático nem substituição de um rascunho existente.

### Contrato privado v1

- `POST /crm/v1/appointments/slots`: consulta `BuscaDeVagasService` mantendo profissional, sala, duração e paciente.
- `POST /crm/v1/appointments/reschedule`: reconfere paciente/telefone, revisão, estado do horário, vaga e conflitos; chama `AgendaService.RemarcarAsync`, preservando modalidade e observações.
- Identificador de comando vinculado ao conteúdo. Recibo e alteração clínica são gravados na mesma transação. Repetir o comando retorna o recibo original; reutilizá-lo com outro conteúdo é recusado.
- A revisão considera também sala, duração, encaixe e observações.
- O CRM persiste a consulta de vagas e o pedido antes da chamada. Resultado incerto permanece recuperável após reinício; outro pedido para o mesmo horário é bloqueado enquanto houver resultado pendente.
- Recepção confirma paciente e horário; a associação por telefone continua não sendo comprovação de identidade. A IA não recebe ferramentas para executar estas operações.
- Remarcação confirmada e envio da mensagem são eventos separados. O histórico não afirma entrega ao paciente.
- A confirmação do horário anterior é registrada na auditoria e reaberta para a nova data. Preparar a mensagem exige nova consulta à clínica: se a revisão mudou depois do recibo, o CRM recusa um rascunho desatualizado.

### Ativação e limites

`CRM_SCHEDULING_ENABLED=true` é necessário **no CRM e na ponte** para liberar escrita. Por padrão fica desligado. Não foi ligado na clínica real. O teste Luna permanece isolado do banco clínico.

Antes da ativação, homologar com cópia autorizada do PostgreSQL: permissões mínimas de leitura/escrita e auditoria, transação, concorrência com o aplicativo Clinica, alterações em profissional/sala/bloqueios e recuperação após queda. A ponte trava a escrita da tabela `Agendamentos` durante a revalidação e gravação; medir impacto e espera antes da produção. Não presumir que as permissões antigas de confirmação/cancelamento sejam suficientes para remarcação.

Os testes locais usam SQLite e conectores simulados. Cobrem preservação de recursos, repetição de comando, paciente errado com telefone compartilhado, revisão alterada, vaga ocupada após a consulta, check-in, falha de conexão e retomada. Não comprovam concorrência entre todos os clientes do PostgreSQL em produção.

O contrato v1 está na ponte do CRM e ainda usa bibliotecas Clinica incorporadas. Migrar sua manutenção para o repositório principal Clinica e alinhar as versões continua pendente. Esta entrega trata horários existentes; novo agendamento, preferências compartilhadas, métricas de conversão, voz/transcrição e homologação operacional completa seguem no plano.


## Correção do teste na caixa de entrada — 30/09/2026

O botão “Enviar no teste” recebia a mensagem fictícia, mas não solicitava uma resposta quando a configuração estava em sugestões (`copilot`). A interface anunciava processamento automático mesmo sem trabalho na fila. Essa foi a causa da mensagem sobre horário ficar sem resposta.

- O envio de teste agora gera e registra a resposta na própria conversa fictícia em modo de sugestões. A conversa dispõe de “Mensagem do paciente fictício” e “Responder mensagem pendente”; repetir o segundo comando não duplica uma resposta já registrada.
- O fluxo exige demonstração local, gestão e o contato fictício reservado. Não cria envio externo. Conversa assumida, encerrada ou encaminhada à recepção impede novas respostas da Jade. Mudanças de versão durante a geração impedem gravação de uma resposta desatualizada.
- Limites e indisponibilidade do provedor ficam visíveis como aviso e nota interna vinculada à mensagem recebida. Não são gravados como uma resposta enviada ao paciente.
- Perguntas simples e inequívocas sobre horário podem usar diretamente o único artigo publicado “Horários de funcionamento”, com a origem oficial de contato. A resposta conserva o texto publicado; auditoria e resultado indicam que não houve chamada ao Luna. Rascunhos, artigos arquivados e perguntas sobre horário individual de consulta não seguem esse caminho.
- A política foi atualizada para a versão 10. O modo automático real continua dependente dos testes e requisitos existentes. Esta correção não habilita atendimento automático na produção.

Validação: 40 testes focados de OpenAI/memória/demonstração e 123 testes de JavaScript passaram. Antes dos oito novos casos de demonstração, 92 testes selecionados de OpenAI, recepção e automação também passaram. Os novos casos cobrem idempotência, ausência de envio externo, artigo não publicado, consulta individual, limite do provedor, controle humano, permissões, isolamento do ambiente e concorrência.

No navegador, a mensagem pendente “Bom dia!Que horas abre a clinica?” recebeu o artigo oficial; uma nova pergunta enviada pelo campo de paciente também recebeu resposta. Nenhuma dessas verificações chamou o Luna. A tela foi conferida visualmente e não apresentou erros de JavaScript. O bloqueio externo descrito acima não foi considerado resolvido por essas respostas locais.
