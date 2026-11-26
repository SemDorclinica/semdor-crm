# Reserva de horário sem ficha: a metade do CRM (nov/2026)

**O que é:** a pessoa que chegou por anúncio só pergunta, e a recepção quer segurar um horário sem fazer cadastro
nem pedir CPF pelo WhatsApp. Quem decide é o Clinica. A regra, a entidade, a LGPD e a comparação das opções estão em
`Clinica/docs/reserva-de-horario-sem-ficha.md`. Aqui ficam só as rotas da conversa, que levam o pedido até a ponte.

## Rotas (servidor)

| Rota | Quem pode | O que faz |
|---|---|---|
| `GET /api/conversations/{id}/reservations` | quem vê a conversa | as reservas deste telefone, inclusive o histórico (desmarcada, não veio, virou agendamento) |
| `POST /api/conversations/{id}/reservations` | a atendente dona da conversa | reserva só com o nome, o horário, quem atende e particular ou convênio |
| `POST …/reservations/{reservaId}/cancel` | dona | desmarca com `Revision` e um dos três motivos |
| `POST …/reservations/{reservaId}/reschedule` | dona | remarca a mesma reserva para outro horário |

- **O telefone é sempre o da conversa.** A tela não manda telefone, e a ponte recusa reserva de outro telefone.
- **Ficam atrás de `CRM_BOOKING_ENABLED`**, a mesma chave da agenda na conversa. Sem ela, a lista vem vazia
  (`enabled:false`) e gravar é recusado.
- **Nada sai para o paciente.** A trilha da conversa registra "Reservou/Remarcou/Desmarcou horário sem ficha nº N"
  sem o nome, e a mensagem pronta fica com a recepção.
- **Repetir não duplica.** A ponte devolve a mesma reserva para o mesmo telefone, profissional e horário. A revisão
  impede que a ação seja feita sobre uma reserva desatualizada.
- O contrato é `ClinicContracts.cs`, **idêntico** ao do Clinica, com os records acrescentados no fim.
  `ApiParaOsApps.cs` não mudou: os apps reservam direto pelo serviço do Clinica.

## Lembrete da véspera (decisão do dono)

- A ponte manda as reservas abertas em `ClinicSnapshot.Reservations`, um campo novo no fim do contrato, com Id
  **negativo** e sem ficha. Elas ficam fora de `Appointments`, então não entram no contexto da conversa, na ficha nem
  na agenda.
- `PlanReminders` dá a elas o **mesmo** pedido de confirmação (mesmo modelo, mesma hora), e **só** ele: a mensagem de
  "agendamento feito" não sai para reserva.
- A resposta (CONFIRMAR, CANCELAR ou REMARCAR) volta pela mesma `/crm/decision`, e a ponte grava na reserva.
- O sino (`ReceptionNotices`) avisa de quem confirmou, de quem não vem e de quem não respondeu.
- Se a reserva vira paciente no mesmo horário, o agendamento novo não recebe um segundo lembrete
  (`Store.JaLembradoPelaReserva`).

## O que NÃO foi feito, e por quê

- **A tela da aba Agenda no CRM web** (botão "Reservar horário", cartão "Reserva · sem ficha", Remarcar e Desmarcar)
  segue a proposta do Design SemDor, que depende da aprovação do dono. As rotas acima já são o que ela vai chamar.
- **"Virar paciente"** é feito no balcão, nos apps: é lá que se pede o CPF e se escolhe a ficha.

## 🧑‍💻 UX
- A recepção segura o horário de dentro da conversa, sem trocar de sistema e sem cadastro.
- A recusa chega com a frase da clínica (por exemplo, "Horário reservado para… Desmarque ou use Virar paciente").

## 🛠️ DX
- Um serviço fino (`ClinicReservations`) e quatro rotas. A regra continua no Clinica, atrás da ponte.
- Os testes estão em `ClinicReservationsTests`, com um conector falso.

## 🤝 CX
- Ponte antiga responde "Atualize a ponte…" (o padrão das rotas novas), sem erro genérico.
- Nada é enviado sozinho, então não há custo de mensagem nem texto que a clínica não revisou.
