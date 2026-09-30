# IA suspensa; prioridade em agenda e confirmações

Decisão da clínica em **30/09/2026**: interromper o atendimento de IA e adiar sua entrada em produção. A prioridade escolhida é integrar **agenda e confirmações** ao sistema Clinica. Esta entrega foi preparada e validada localmente; não houve implantação no servidor, envio a pacientes ou escrita no banco clínico real.

## Pausa aplicada

`CRM_AI_SUSPENDED` fica ligado por padrão em todos os perfis. Na inicialização, o CRM desabilita a configuração da IA e a coleta de aprendizado, cancela trabalhos de resposta pendentes e encaminha conversas que estavam com a IA para a recepção, sem enviar uma mensagem automática ao paciente. Reiniciar mantém a suspensão. O modo interno `observer` permanece apenas como configuração inativa: a coleta também está desligada.

Enquanto suspensa, a aplicação recusa reativação da IA, início de observação, coleta de aprendizado e geração de respostas. A verificação de conexão não chama o provedor. A interface identifica **IA suspensa**, bloqueia os controles correspondentes e mantém o atendimento humano disponível.

Histórico, base, exemplos, avaliações, memória persistida e consumo anterior foram preservados. O arquivo local de credencial continua fora do Git. O iniciador `tools/iniciar-crm-luna.ps1` mantém o nome e o banco de teste para compatibilidade, mas agora inicia o CRM com IA suspensa, sem carregar a chave OpenAI. A instalação local continua na porta 5187, sem WhatsApp e sem conexão clínica real.

Não foi alterada nem inspecionada a configuração do servidor remoto nesta entrega. O comportamento padrão será aplicado quando este código for instalado. Uma futura retomada exige nova decisão da clínica, alteração explícita de `CRM_AI_SUSPENDED` para `false`, configuração compatível com o perfil e novos testes. Apenas remover a suspensão não constitui autorização para atendimento automático; as proteções de produção continuam existentes.

## Trabalho de IA preservado

| Recurso | O que existe | Situação atual |
| --- | --- | --- |
| Jade / Luna | Conector OpenAI pela Responses API, respostas estruturadas, limites de consumo e tratamento de erros | Geração suspensa |
| Base administrativa | 16 orientações e 9 exemplos derivados do site oficial, com origem e versões | Preservada; sem uso para responder |
| Consulta de conhecimento | Ferramenta de leitura limitada aos conteúdos publicados | Execução suspensa |
| Memória | Relatos por conversa, correção, isolamento e validade de 30 dias | Preservada; não há atendimento ativo |
| Aprendizado da recepção | Candidatos extraídos de respostas humanas e revisão antes de publicação | Coleta desligada |
| Simulador e caixa de entrada fictícia | Teste isolado, histórico, encaminhamento e diagnóstico de falhas | Novas respostas bloqueadas |
| Métricas e avaliação | Consumo, duração, fontes, testes e retorno da equipe | Histórico disponível |

A memória não altera os pesos do modelo nem transforma falas de pacientes em conhecimento geral. As evidências e limitações anteriores estão no [registro histórico do teste](teste-luna-e-remarcacao.md). As instruções de ativação desse registro foram substituídas por esta decisão.

## Integração com o Clinica

O CRM já tinha sincronização de agenda, lembretes, interpretação de respostas explícitas, confirmação/cancelamento, recall e contexto por paciente. A lacuna estrutural era manter a ponte com cópias das bibliotecas clínicas dentro do CRM.

A ponte foi adicionada ao **repositório principal Clinica**, referenciando suas bibliotecas atuais. O projeto `Clinica.Crm.Contracts` concentra os DTOs dessa ponte. A cópia de contratos no CRM permanece compatível, mas ainda precisa de distribuição versionada entre os dois repositórios. A cópia antiga da ponte permanece para regressão local e teve a publicação bloqueada para evitar implantar bibliotecas clínicas antigas.

| Fluxo | Resultado disponível nesta entrega | Próxima validação |
| --- | --- | --- |
| Agenda | Rotas antigas preservadas e leitura v1 na ponte canônica | Sincronização com o CRM em ambiente clínico de homologação |
| Confirmação | Registra intenção de comparecer, valida telefone/revisão e evita repetição do mesmo comando | Fluxo completo com webhook do provedor e atualização visível no Clinica |
| Cancelamento | Reutiliza a regra atual de cancelamento do Clinica | Efeitos clínicos e guias em PostgreSQL autorizado |
| Lembrete | Contratos e registro de notificação preservados | Modelo aprovado, envio/entrega e retorno ao CRM |
| Remarcação | Código anterior incorporado à ponte atual; continua exigindo habilitação explícita | Concorrência, permissões e recuperação no PostgreSQL antes de ativar |

**Confirmar pelo WhatsApp não registra chegada, atendimento realizado ou faturamento.** Confirmação clínica e entrega da mensagem são eventos diferentes. O fluxo não depende de IA. A recepção continua responsável por identificar o paciente correto, especialmente quando várias pessoas usam o mesmo telefone.

O contrato, a configuração e o roteiro de homologação estão em `docs/integracao-crm-agenda-confirmacoes.md` no repositório Clinica. O CRM continua usando `/crm/snapshot` e `/crm/decision`, compatíveis com a nova ponte; os aliases v1 permitem evolução gradual.

## Ordem da próxima entrega operacional

1. Instalar a ponte canônica em homologação e alinhar a versão do CRM, sem ativar envios externos.
2. Conferir horários, paciente, profissional, estado e revisões entre as duas telas, incluindo telefone compartilhado e alteração feita diretamente no Clinica.
3. Validar lembrete e resposta explícita de confirmação/cancelamento, webhook repetido, indisponibilidade e retomada. Conferir auditoria e ausência de check-in automático.
4. Homologar o provedor oficial do WhatsApp e seus modelos com destinatários de teste.
5. Registrar a validação da recepção e o plano de instalação/reversão antes de uma implantação em produção.

Novo agendamento foi implementado para teste local, com calendário na conversa, busca por preferência e reserva temporária de cinco minutos. O [registro da primeira etapa](agenda-na-conversa.md) descreve o uso, as proteções e a ativação ainda pendente no ambiente real. Paginação da agenda, sincronização incremental e distribuição versionada dos contratos continuam pendentes. A leitura geral antiga limita o intervalo a cerca de um dia anterior até 32 dias futuros e a 5.000 registros; a nova busca trabalha com até 60 dias. Remarcação e novo agendamento não foram ligados na clínica real.

## Evidências desta entrega

- 531 testes .NET do CRM e 20 da ponte histórica aprovados.
- 25 testes da ponte canônica aprovados, incluindo HTTP, autenticação privada, compatibilidade das rotas, repetição de comandos, ausência de check-in e remarcação desabilitada.
- 123 testes JavaScript aprovados; sintaxe da interface verificada.
- CRM local reiniciado e conferido no navegador: aviso de suspensão, coleta e verificação de conexão bloqueadas, agenda acessível e compositor humano preservado. A API confirmou IA e coleta desligadas, 17 registros de conhecimento (incluindo o conteúdo fictício arquivado) e 9 exemplos preservados. Uma tentativa de geração retornou HTTP 409. Nenhum erro de JavaScript foi observado.
- Bancos isolados e dados fictícios. Esses testes não substituem a homologação concorrente em PostgreSQL nem comprovam implantação.
- Jev revisou seis critérios sobre pausa, agenda, confirmação, idempotência, remarcação e privacidade. O [relatório auxiliar](pausa-ia-integracao-clinica-jev.json) registra respostas, confiança e hashes dos trechos avaliados. Não é certificação de produção.
- As orientações do OpenAI Developers sobre agentes e avaliação foram consultadas para preservar os componentes existentes e separar execução, resultado e validação. Não foi introduzido novo agente nem feita chamada ao Luna nesta entrega.
