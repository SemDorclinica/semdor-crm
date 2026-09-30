# Conversas e transferências entre atendentes

As melhorias estão implementadas no SemDor CRM para teste local. A recepção pode transferir uma conversa com aceite, organizar o acompanhamento e destacar informações do histórico. O contexto da transferência é opcional. A IA permanece suspensa e não houve publicação em produção.

## Transferir um atendimento

Na conversa, clique em **Transferir**, escolha a fila e o atendente e confirme. O responsável atual continua atendendo até o destinatário aceitar. A gestão também pode solicitar a transferência de uma conversa de outro responsável, pelo mesmo fluxo da tela.

O destinatário recebe o convite em **Minha atenção** e pode aceitar ou recusar. Uma recusa exige um breve motivo e mantém o responsável anterior. O responsável atual ou quem solicitou pode cancelar um pedido pendente. O histórico de movimentações registra cada decisão. Ao aceitar, o contexto opcional é adicionado às notas internas, uma única vez.

**Deixar na fila** continua sendo uma opção explícita: remove o responsável imediatamente e disponibiliza a conversa para a equipe da fila escolhida. Como não há destinatário individual, essa opção não exige aceite.

Existe somente um pedido pendente por conversa. O CRM confere novamente a permissão na fila e o limite de atendimentos no aceite. Um envio em andamento impede a troca naquele instante. Encerramento ou alteração do responsável/fila invalida pedidos antigos. Cliques repetidos não repetem o aceite nem a nota.

Um destinatário de outra fila vê apenas o convite, com nome do contato, remetente, destino e contexto opcional. As mensagens, anexos e demais dados da conversa ficam disponíveis após o aceite. Somente o responsável por uma conversa aberta pode responder.

## Acompanhamento e lembretes

O seletor **Acompanhamento** permite escolher:

| Situação | Uso |
| --- | --- |
| Precisa de resposta | A recepção precisa continuar a conversa |
| Aguardando paciente | A equipe aguarda uma resposta do paciente |
| Aguardando equipe | A resposta depende de uma providência interna |
| Retomar depois | A recepção define data e hora para voltar ao atendimento |

**Lembrar de retomar** salva o horário na conversa. O responsável continua sendo o mesmo e o lembrete acompanha uma transferência aceita. Quando o horário chega, a conversa aparece como **Retorno vencido** em Minha atenção. A recepção pode definir outro horário ou mudar o acompanhamento para concluir esse lembrete.

Uma nova mensagem do paciente muda o acompanhamento para **Precisa de resposta** e remove o lembrete futuro. Mensagens duplicadas ou antigas, anteriores à definição do acompanhamento, não reiniciam esse processo. Encerrar a conversa remove o lembrete. Os lembretes ficam salvos mesmo após reiniciar o CRM.

O horário do formulário usa o fuso do computador da atendente; o servidor guarda o instante com fuso. A data precisa estar no futuro, no máximo um ano à frente. Esses lembretes aparecem dentro do CRM e não enviam mensagens, notificações externas ou respostas automáticas.

Os filtros da lista incluem acompanhamento e retornos vencidos. O acompanhamento não altera a etapa do funil nem apaga os tempos de espera usados nos indicadores.

## Minha atenção

O botão no cabeçalho reúne transferências recebidas, retornos vencidos, conversas próprias que precisam de resposta e falhas ou envios sem confirmação. Cada item abre a conversa correspondente; um convite permite aceitar ou recusar diretamente.

O contador representa pendências: uma conversa pode ter, por exemplo, um retorno vencido e uma falha de envio. Uma falha continua visível enquanto a conversa estiver aberta e o envio permanecer com esse estado. A área não tenta reenviar mensagens automaticamente. As informações são consultadas periodicamente enquanto o CRM está aberto, inclusive com o painel de atenção aberto.

## Histórico e visualização simultânea

O filtro do histórico separa **Tudo**, **Mensagens**, **Anexos** e **Notas internas**. A busca também encontra nomes de arquivos. O responsável pode fixar até cinco notas, que permanecem acessíveis acima do histórico e acompanham a conversa. Fixar ou desafixar não altera o texto original e fica registrado nas movimentações.

A última conclusão continua destacada quando a conversa é reaberta. As demais conclusões e movimentações permanecem na ficha do contato.

**Visualizando também** indica colegas com a conversa aberta em uma aba visível. A indicação é renovada a cada 15 segundos e expira em 45 segundos sem atualização. Logout, troca de conversa, aba oculta, reinício do servidor e perda de acesso removem ou invalidam a indicação. Visualizar não concede permissão para enviar mensagens e não altera a versão da conversa.

## Escopo preservado

Não foram incluídos pedir ajuda sem transferir, contexto obrigatório na solicitação de transferência ou passagem de turno em lote. Não foram adicionados pagamentos nem retomado o atendimento por IA.

## Implementação e verificação

Os dados de acompanhamento, transferências e notas fixadas são campos adicionais no registro JSON da conversa em SQLite. Conversas anteriores continuam compatíveis, sem migração no banco do sistema Clínico. A presença por aba usa registros temporários separados, vinculados à sessão autenticada.

As rotas novas usam a autenticação e a proteção antifalsificação existentes. Solicitação, decisão, encerramento e envio disputam a mesma transação de escrita para evitar trocas simultâneas de responsável.

| Operação | Rota |
| --- | --- |
| Solicitar transferência ou liberar para fila | `POST /api/conversations/{id}/transfer-requests` |
| Aceitar, recusar ou cancelar | `POST /api/transfers/{requestId}/{accept\|reject\|cancel}` |
| Consultar pendências pessoais | `GET /api/conversation-attention` |
| Alterar acompanhamento | `POST /api/conversations/{id}/followup` |
| Fixar ou desafixar nota | `POST /api/conversations/{id}/pin-note` |
| Atualizar visualização da aba | `POST /api/conversation-view` |

A rota HTTP anterior `/transfer` também solicita aceite quando há um destinatário. A rota administrativa `/reassign` permanece disponível como intervenção imediata da gestão, com as verificações e o motivo exigidos anteriormente; o botão de transferência da tela agora usa o fluxo com aceite. Nenhuma nova ação envia mensagem ao paciente.

Os testes cobrem permissões entre filas, autenticação, proteção antifalsificação, limite de atendimentos, concorrência entre aceite e cancelamento, envio em andamento, repetição de pedidos, encerramento, persistência e despertar de lembretes, notas fixadas e expiração da visualização. No navegador, duas sessões de demonstração validaram a transferência sem contexto, aceite, recusa, cancelamento, preservação de rascunho, bloqueio do antigo responsável, lembrete, nota fixada, filtro de notas e visualização simultânea.
