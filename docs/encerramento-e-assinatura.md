# Encerramento por inatividade e nome da secretária na mensagem (out/2026)

Pedido da direção em 26/10/2026, depois de conferir a produção: o menu e a distribuição por setor
estavam ligados, mas só um menu saiu em 7 dias. A causa: o menu só aparece em conversa nova ou
encerrada, e quase nenhuma era encerrada (5 de 91). As 79 conversas sem responsável tinham sido
abertas pela clínica (pedido de confirmação, horário marcado), e a resposta do paciente caía nelas.

## O que muda

**Encerramento por inatividade** (`EncerramentoPorInatividade.cs`, `CRM_INACTIVITY_CLOSE_ENABLED=true`):

| Situação | O que acontece |
|---|---|
| A equipe respondeu e o paciente não voltou em 2 h úteis | Sai o aviso "Ainda podemos ajudar em algo?…" |
| 1 h útil depois do aviso, sem resposta | Encerra (resultado "Sem retorno do paciente") e sai a despedida |
| Janela de 24 h do WhatsApp já fechada | Encerra sem mensagem (a Meta não aceitaria texto livre) |
| Só mensagens automáticas da clínica, e do paciente no máximo o toque em Confirmar | Encerra sem mensagem no fim do dia (a partir das 20h) |
| A última mensagem é do paciente | Nunca encerra sozinha |

"Úteis" = segunda a sexta das 7h às 19h e sábado das 7h às 13h (Brasília). A varredura roda no
`ReceptionFlowWorker`, no máximo uma vez por minuto; aviso e despedida vão pela mesma fila das
mensagens automáticas (tipos `idle-warn` e `idle-close`), com a mesma conferência de janela.

**Nome da secretária** (`AssinaturaDaEquipe.cs`, `CRM_AGENT_SIGNATURE_ENABLED=true`): a mensagem
escrita por alguém da equipe sai ao paciente com `*Flávia:*` (negrito) na primeira linha. Só no
envio ao provedor — a conversa guarda o texto como foi escrito, e as telas já mostram o autor.

## UX · DX · CX

- 🧑‍💻 **UX** — a secretária não precisa lembrar de encerrar: a lista fica com o que pede ação, e a
  mensagem seguinte do paciente passa pelo menu e chega ao setor certo. Quem volta em até 7 dias
  reencontra quem atendeu (regra de retorno que já existia). O paciente sabe com quem fala.
- 🛠️ **DX** — duas peças novas, cada uma num arquivo, desligadas sem a variável. Nenhuma tabela
  nova: só o campo `IdleWarnedAt` na conversa. Testes em `EncerramentoEAssinaturaTests.cs`.
- 🤝 **CX** — atendimento com cara profissional (aviso, despedida, nome de quem atende), sem
  custo de SMS: no SMS nada é enviado pelo encerramento e a assinatura não entra.

## O que não foi feito

- **Tempos ajustáveis nas Configurações**: a direção aprovou 2 h / 1 h; ficam no código até alguém
  pedir para mudar (uma porta a menos para errar).
- **Pesquisa de satisfação na despedida**: não pedida.
- **Expediente da recepção no CRM** (`ReceptionHours`) continua desligado; o encerramento usa o
  horário fixo acima.
