# Encerramento por inatividade e nome da secretária na mensagem (out/2026)

Pedido da direção em 26/10/2026, depois de conferir a produção: o menu e a distribuição por setor
estavam ligados, mas só um menu saiu em 7 dias. A causa: o menu só aparece em conversa nova ou
encerrada, e quase nenhuma era encerrada (5 de 91). As 79 conversas sem responsável tinham sido
abertas pela clínica (pedido de confirmação, horário marcado), e a resposta do paciente caía nelas.

## O que muda

**Encerramento por inatividade** (`EncerramentoPorInatividade.cs`, `CRM_INACTIVITY_CLOSE_ENABLED=true`):

| Situação | O que acontece |
|---|---|
| A equipe respondeu e o paciente não voltou em 3 h úteis | Encerra **sem mensagem** (resultado "Sem retorno do paciente") |
| Só mensagens automáticas da clínica, e do paciente no máximo o toque em Confirmar | Encerra sem mensagem no fim do dia (a partir das 20h) |
| A última mensagem é do paciente | Nunca encerra sozinha |

"Úteis" = segunda a sexta das 7h às 19h e sábado das 7h às 13h (Brasília). A varredura roda no
`ReceptionFlowWorker`, no máximo uma vez por minuto.

**Nov/2026 — encerramento silencioso.** O dono pediu para tirar a mensagem automática de encerramento:
o aviso "Ainda podemos ajudar em algo?…" e a despedida "Atendimento encerrado…" saíram por inteiro
(textos, tipos de envio `idle-warn`/`idle-close` e o campo `IdleWarnedAt`). Os 2 h + 1 h viraram 3 h
úteis corridas, sem mensagem. Aviso ou despedida que tenham ficado na fila da versão anterior viram
"skipped" na primeira varredura e não saem. Ver `docs/menos-mensagens-automaticas.md`.

**Nome da secretária** (`AssinaturaDaEquipe.cs`, `CRM_AGENT_SIGNATURE_ENABLED=true`): a mensagem
escrita por alguém da equipe sai ao paciente com `*Flávia:*` (negrito) na primeira linha. Só no
envio ao provedor — a conversa guarda o texto como foi escrito, e as telas já mostram o autor.

## UX · DX · CX

- 🧑‍💻 **UX** — a secretária não precisa lembrar de encerrar: a lista fica com o que pede ação, e a
  mensagem seguinte do paciente passa pelo menu e chega ao setor certo. Quem volta em até 7 dias
  reencontra quem atendeu (regra de retorno que já existia). O paciente sabe com quem fala.
- 🛠️ **DX** — duas peças novas, cada uma num arquivo, desligadas sem a variável. Nenhuma tabela
  nem campo novo (o `IdleWarnedAt` saiu em nov/2026). Testes em `EncerramentoEAssinaturaTests.cs`.
- 🤝 **CX** — o encerramento não fala com o paciente (nem aviso nem despedida, decisão do dono em
  nov/2026); o paciente sabe com quem fala pelo nome de quem atende. Sem custo de SMS.

## O que não foi feito

- **Tempos ajustáveis nas Configurações**: a direção aprovou 3 h úteis; ficam no código até alguém
  pedir para mudar (uma porta a menos para errar).
- **Expediente da recepção no CRM** (`ReceptionHours`) continua desligado; o encerramento usa o
  horário fixo acima.
