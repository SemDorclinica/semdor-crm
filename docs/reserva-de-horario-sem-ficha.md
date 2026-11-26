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

## A tela (aba Agenda da conversa, proposta aprovada do Design SemDor)

- **Sem ficha**, o cartão do contato diz: "Dá para reservar só com o nome; o cadastro fica para o balcão."
- **Vagas e calendário** funcionam como para quem tem ficha. Escolher um horário abre **Reservar o horário**: o Nome
  (do WhatsApp, corrigível), Particular | Convênio, "Qual convênio" (sem carteirinha) e o aviso "É uma reserva, não um
  cadastro…".
- **O cartão da reserva** tem contorno tracejado azul e o selo "sem ficha", com Remarcar (mesmo atendimento e
  profissional, outro horário) e Desmarcar (os três motivos).
- **No limite de 2** abertas, a tela avisa antes, e quem recusa é o servidor.
- Cada ação deixa a mensagem pronta no campo (`Mensagens.reserva`, `reservaRemarcada`, `reservaCancelada`, cópia literal
  do Clinica #414). Nada sai sozinho.
- O HTML é puro (`htmlReservas`, `htmlReservar`, `htmlDesmarcarReserva`) e tem teste em `tests/agenda-na-conversa.test.cjs`.
- O teste de corte (`tools/responsivo/agenda-sem-corte.mjs`) cobre as telas em 360, 390, 430, 1024 e 1366, inclusive
  o toque de 44 px no celular. `FOTOS=pasta` guarda as fotos para o QA.

## O que NÃO foi feito, e por quê

- **"Virar paciente"** é feito no balcão, nos apps: é lá que se pede o CPF e se escolhe a ficha. A ponte não cria
  ficha, e o cartão diz isso.
- **A resposta ao lembrete no cartão da reserva** não aparece aqui. Ela chega pelo sino (confirmou, não vem, sem
  resposta) e na grade dos apps.

## 🧑‍💻 UX
- A recepção segura o horário de dentro da conversa, sem trocar de sistema e sem cadastro: Agenda → horário → Reservar
  → enviar.
- A recusa chega com a frase da clínica (por exemplo, "Horário reservado para… Desmarque ou use Virar paciente").

## 🛠️ DX
- Um serviço fino (`ClinicReservations`) e quatro rotas. A regra continua no Clinica, atrás da ponte.
- Os testes estão em `ClinicReservationsTests`, com um conector falso.

## 🤝 CX
- Ponte antiga responde "Atualize a ponte…" (o padrão das rotas novas), sem erro genérico.
- Nada é enviado sozinho, então não há custo de mensagem nem texto que a clínica não revisou.
