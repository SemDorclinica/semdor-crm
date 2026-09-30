# Agenda e retornos dentro da conversa

Entrega de 29/09/2026, sobre a revisão do atendimento.

Este documento registra a entrega original e sua validação histórica.
A separação atual de registros quando há telefone compartilhado está descrita em
[Contexto por paciente](crm-contexto-por-paciente.md); a tela aguarda a seleção
antes de mostrar registros individuais de mais de uma pessoa.

## Como usar

Na conversa, clique em **Agenda e retornos**, ao lado da fila e da atendente. A tela reúne:

- Consultas associadas ao telefone no período sincronizado da agenda (próximos 32 dias), com paciente, horário de Brasília, especialidade, profissional e situação da confirmação.
- Recalls do sistema e acompanhamento por retorno, BSV e acupuntura: data de referência, dias decorridos, último/próximo contato quando disponíveis e motivo de bloqueio ou espera.
- Situação geral dos lembretes e do recall automático, inclusive quando estão pausados.
- Tarefas em aberto acessíveis à pessoa conectada e últimas 30 ações de integração desta conversa.
- Data da sincronização de cada origem e aviso quando falta informação ou o registro tem mais de cinco minutos.

**Preparar acompanhamento** abre o formulário de tarefa com a conversa vinculada, nome e contexto do registro escolhido. Confira descrição, prazo e responsável antes de salvar. Se já houver tarefa equivalente, abra a tarefa existente: preparar um acompanhamento não deduplica tarefas pelo texto. Esta ação não envia mensagem nem altera consultas.

Na página **Agenda**, o botão **Abrir atendimento** abre o histórico quando há uma única conversa acessível para aquele telefone. Se não houver ou existirem conversas em vários números, prepara o formulário de atendimento para conferir o número de origem. As restrições do destinatário de teste continuam valendo.

## Origem e acesso

Os dados vêm da integração existente com o servidor da clínica. A agenda é consultada pelo processo de sincronização aproximadamente a cada minuto; recall, a cada dois minutos. “Atualizar dados” recarrega a última sincronização disponível, sem forçar um novo acesso externo. Uma conexão interrompida mantém a última fotografia identificada pela data.

A associação é pelo telefone, não uma confirmação da identidade. Quando os registros incluem mais de um identificador de paciente, a tela destaca telefone compartilhado. Os nomes permanecem em cada consulta e modalidade. A ausência de registro não prova ausência de tratamento, especialmente fora da janela da agenda ou das regras do recall.

O endpoint `/api/conversations/{id}/clinic-context` verifica o acesso à conversa no servidor. Retorna somente agenda e recall do telefone correspondente, tarefas permitidas e atividades daquela conversa. Não retorna tokens de confirmação nem comandos da integração. A abertura da tela é uma leitura: não ativa lembretes ou recall, não cria tarefas automaticamente e não envia WhatsApp.

## Validação

- 111 testes .NET do CRM passaram. Os novos cenários incluem consulta fora da fila, isolamento por telefone, telefone compartilhado, sincronização ausente/antiga, tarefas alheias e recall globalmente pausado.
- Os 10 testes JavaScript existentes passaram; a sintaxe foi verificada.
- No navegador, com dados fictícios: agenda, BSV e acupuntura apareceram juntos; foi preparada e salva uma tarefa de BSV, depois encontrada no contexto da conversa; o atalho da agenda abriu o histórico correto.
- No piloto real, a tela foi consultada com sucesso. Os registros de recall do telefone de teste apareceram. Nenhuma tarefa real, consulta ou mensagem foi criada por essa validação.
- O Jev avaliou sete critérios e marcou atendimento em todos. Relatório: `crm-improvement-patient-context-after-jev.json`. A revisão é auxiliar, sem substituir os testes.

O percurso original foi validado na compilação `ClinicContext`, em `http://127.0.0.1:5187`.
O [plano atual](crm-producao-plano.md) registra as condições de produção e os critérios ainda pendentes.
