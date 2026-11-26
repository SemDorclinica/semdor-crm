# A agenda dentro da conversa do WhatsApp (26/11/2026)

O dono pediu "agenda dentro da conversa do WhatsApp": marcar, desmarcar, remarcar e ver disponibilidade sem sair da conversa.

A proposta aprovada é do Design SemDor e está em `Shared/Clinica/crm-ux/proposta/agenda-na-conversa/`. O Design SemDor faz o mesmo desenho nos apps Recepção e Gerente; este documento é a parte do CRM web e do celular.

## Decisões do dono

1. **Todas as especialidades aparecem**, desde que algum profissional atenda.
2. **Toda a recepção marca e desmarca.** Não há permissão extra para desmarcar.
3. **Os textos das mensagens prontas são os do protótipo.**
4. **A ficha se vincula sozinha pelo telefone** quando o número tem exatamente UMA ficha:
   - fica registrado na trilha e aparece "Não é esta pessoa? Trocar";
   - com 2 ou mais fichas, a recepção escolhe;
   - sem ficha, a tela pede para buscar.

## Como funciona

**Onde fica.** A aba **Agenda** do painel do contato, ao lado da conversa. Ela abre:
- pelo botão **Agenda** no topo da conversa;
- pelo "Agendar" do cartão do paciente;
- pelo "Remarcar" da faixa do paciente;
- pelo "Remarcar" de "Agenda e retornos".

**Larguras:**
- No notebook (1366 px), o painel alarga para 380 px e a lista de conversas encolhe para 272 px. A conversa continua visível e com o campo de mensagem ativo.
- No celular (≤ 760 px), a aba vira uma folha de tela cheia. Ao concluir uma ação, volta para a conversa com a mensagem pronta.

**Nenhuma regra de agenda nova.** Tudo passa pelas rotas da conversa que já falavam com a ponte do Clinica:

| O quê | Rota (por conversa) | No Clinica |
|---|---|---|
| Horários da paciente | `GET clinic-context` | a agenda sincronizada |
| Vagas | `POST booking/slots`, uma busca por profissional elegível, em fila | `BuscaDeVagas` |
| Marcar | `POST booking/hold` → `booking/confirm` (no mesmo toque; o resumo é a confirmação) | `AgendaService.AgendarAsync` |
| Remarcar | `POST scheduling/slots` → `scheduling/reschedule` | mesmo profissional e atendimento |
| Desmarcar | `POST scheduling/cancel`, com motivo obrigatório | `CancelarAsync`, que suspende as guias |

A recusa da agenda aparece no próprio painel, com a frase da ponte. Exemplos: prazo do convênio, conflito, vaga que deixou de existir.

**Nada sai sozinho.** Depois de marcar, remarcar ou desmarcar, a mensagem pronta vai para o campo da conversa, com a faixa "Mensagem pronta. Revise e toque em enviar". "Enviar estes horários" cola 3 opções.

**Os textos são os mesmos dos apps.** O objeto `Mensagens` em `wwwroot/agenda-na-conversa.js` é cópia literal de `RascunhosDaConversa` (Marcação, Remarcação, Cancelamento e ComQuem) e de `AgendaDaConversa.HorariosLivres`, no Clinica (#408). Vale a regra "o mesmo fato tem a mesma palavra nas duas pontas".

`tests/agenda-na-conversa.test.cjs` compara, caractere a caractere, com os exemplos do Clinica. Mudou lá, muda aqui e o teste acusa.

**O calendário é o mesmo dos apps (Clinica #408, 26/11).**
- **Mês inteiro, sempre:** 6 semanas × 7 dias, de domingo a sábado (`gradeDoMes`, cópia da `AgendaDaConversa.GradeDoMes`). Os dias dos meses vizinhos ficam claros, os passados ficam apagados e não se tocam, e a altura não muda de um mês para outro.
- **Células iguais:** o número num círculo centrado e o ponto verde na linha de baixo. O dia escolhido é cheio (#1E62AC) e o de hoje tem contorno.
- **Seletor de mês:** "‹ Novembro 2026 ⌄ › Hoje", com o mês atual e os 6 seguintes (`mesesParaEscolher`, como `MesesAFrente = 6`).
- **Vagas de cada mês:** os primeiros 60 dias vêm de uma busca só. O mês que passa disso busca o mês dele, do dia 1 (ou de hoje) ao último dia. A ponte devolve até 600 vagas por busca (`ClinicBookingBridge.VagasPorBusca`, Clinica #411), o bastante para um mês inteiro.
- **Dia escolhido:** os horários aparecem embaixo do calendário, que continua à vista. Com "Qualquer um", há um botão por horário: o primeiro profissional livre naquele horário (`doDia`, como `DoDia(vagas, dia, umPorHorario)`), com o nome curto embaixo da hora ("Dra. Helena", o mesmo de "Próximas vagas"). O nome inteiro fica no `title`, e nada corta com reticências.
- **Teste de corte:** `tools/responsivo/agenda-sem-corte.mjs` monta o calendário, os campos e os horários com o HTML e o CSS de verdade, no Chromium. Ele roda em 360, 390 e 430 (folha de tela cheia) e em 1366 (painel de 380 px), e reprova quando:
  - algo sai da caixa ou a página rola para o lado;
  - um texto é cortado ou ganha reticências (mês, campos, "Hoje", horas, nome do profissional);
  - a linha do mês fica desalinhada;
  - as células não são iguais ou a grade não tem 6 linhas;
  - a altura muda entre novembro, fevereiro e maio.

  Roda no CI do CRM.
- Fotos: `Shared/Clinica/crm-ux/fotos-agenda-na-conversa/crm-12-*`, `crm-13-*` e `crm-14-*`.

**A ficha pelo telefone.**
- A ponte marca `ClinicPatientCard.AutoVincular`. É um campo no fim do record, com padrão `false`, e o `ClinicContracts.cs` continua idêntico nos dois repositórios.
- A regra de ser a ÚNICA ficha do número mora no Clinica: `Clinica.Domain.FichaPeloTelefone`, com o 9º dígito do celular antigo, a mesma comparação dos apps.
- O CRM (`PatientIdentity.Candidates`) só grava, com a trilha "Ficha vinculada pelo telefone (única com este número)".
- Nunca desfaz a escolha da recepção e nunca religa uma ficha que a recepção desligou.
- Ponte antiga não manda o campo, então nada se vincula sozinho.

**O painel antigo de agendar saiu inteiro.** O `booking.js` e o `booking.css`, com os campos de dias, horários e reserva de 5 minutos, foram removidos. As rotas continuam as mesmas.

## 🧑‍💻 UX

- Marcar passa a ser **Agenda → horário → Marcar → enviar**: 4 toques, sem perder a conversa de vista.
- O calendário tem a mesma cara e as mesmas palavras dos apps. Quem usa os dois não reaprende nada, e o mês não "pula" de altura ao trocar.
- A conversa continua à vista no notebook.
- No celular, a agenda é uma folha com alvos de 44 px e os botões de decisão presos embaixo.
- O resumo antes de marcar mostra paciente, ficha, quando, com quem, o quê e convênio.
- O mesmo dia com outro horário vira aviso.
- "Não vem — remarcar" e "Confirmou" aparecem no horário, com a mesma palavra da agenda do balcão.

## 🛠️ DX

**Peças:**
- um módulo de tela (`agenda-na-conversa.js` + `.css`), com as funções puras testadas em node;
- o campo `AutoVincular` no contrato da ponte;
- o vínculo automático em `PatientIdentity`, com `FichaPeloTelefoneTests`;
- `ContextAppointment.Answer` (a resposta ao lembrete) na rota interna do CRM.

**Para a próxima pessoa:**
- a regra da agenda continua toda no Clinica;
- se uma vaga "some", quem decidiu foi a ponte;
- mexeu no CSS da agenda? Rode `node tools/responsivo/agenda-sem-corte.mjs` (o CI também roda).

## 🤝 CX

- Menos troca de tela e menos horário errado: a ficha é conferida e a regra do convênio aparece na hora.
- A paciente recebe a confirmação logo, porque a mensagem já vem escrita.
- Sem custo novo: não há migração, e o SMS e o WhatsApp não mudam.
- Risco: a ação usa as mesmas rotas que já estavam em produção (`CRM_BOOKING_ENABLED` e `CRM_SCHEDULING_ENABLED` estão ligadas).

## O que não foi feito (e por quê)

- **"Marcar como particular"** (saída do aviso de prazo do convênio, no protótipo): a ponte não oferece marcar fora do convênio. O aviso mostra a frase da agenda e a secretária escolhe outra data.
- **"Ver vagas a partir de 05/12"** como botão: a recusa da ponte é uma frase, sem data estruturada. A secretária usa o calendário.
- **"Cadastrar paciente"** quando o número não tem ficha: o CRM não cria ficha. A tela pede para buscar pelo nome ou pelo documento, ou cadastrar no sistema da clínica.
- **O horário recém-marcado** aparece em "Horários de …" na próxima leitura da agenda (o ciclo da sincronização). O resumo "Marcado ✓" e a trilha já registram na hora.
- **A regra da grade pela ponte:** `GradeDoMes` e `DoDia` são cálculo de calendário puro, sem regra de agenda. Uma rota na ponte só para isso custaria uma ida e volta a cada troca de mês. A cópia é travada por teste, com os mesmos exemplos do Clinica: novembro/2026 começa no domingo 01/11 e janeiro/2027 no 27/12.
- **Mais de 6 profissionais em "Qualquer um":** a busca consulta até 6, em fila, como antes.
