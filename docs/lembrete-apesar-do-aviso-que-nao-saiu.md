# Aviso de agendamento que não saiu não cancela o lembrete (nov/2026)

**Caso real (24/11):** o paciente foi marcado às 12:13. O aviso de agendamento ficou `blocked` ("O número de origem
não está configurado") e tinha o horário antigo. Depois a recepção remarcou para o dia seguinte, e às 16:30 da
véspera o pedido de confirmação **não foi planejado**: o paciente ficou sem nenhuma mensagem.

**Causa:** a regra "marcado hoje e já avisado" (`ClinicFlow.PlanReminders`) pulava o lembrete sempre que existia um
aviso `booked` para o horário, em qualquer estado.

## A regra agora (`Store.AvisoDeMarcacaoDizOHorario`, pura, com teste)
O lembrete só é pulado quando o aviso de agendamento diz ao paciente o horário **atual**:
- o aviso **saiu** (`accepted`, `delivered`, `seen`, `simulated`) ou **ainda vai sair** (`queued`, `planned`,
  `processing`). É planejado na mesma volta do lembrete, e contar só o que já saiu mandaria duas mensagens a todo
  marcado hoje;
- e com o **mesmo início** (`StartsAt`). Remarcado depois do aviso, o aviso disse o horário velho.

Os estados `blocked`, `failed`, `skipped`, `uncertain` e `attention` não contam: o lembrete é planejado normalmente.

O início é comparado pelo `StartsAt`, não pela `Revision`, porque a revisão muda com qualquer edição (uma observação,
por exemplo). Comparar a revisão mandaria uma segunda mensagem sobre o mesmo horário.

## UX · DX · CX
- 🧑‍💻 **UX:** o paciente sempre recebe ao menos uma mensagem com o horário certo, e a recepção não precisa
  descobrir o caso pela rodada.
- 🛠️ **DX:** uma função pura, com quatro testes: aviso bloqueado; aviso entregue com o mesmo horário; aviso entregue
  e depois remarcado; e o caso real ponta a ponta. Sem a correção, o teste ponta a ponta reprova.
- 🤝 **CX:** sem aviso perdido por causa de configuração. O aviso duplicado continua impedido quando o primeiro
  já disse o horário certo.

## O que não foi feito
Nada mais no fluxo mudou: nem o envio do aviso nem a janela do lembrete.
