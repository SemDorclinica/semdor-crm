# Remarcação pedida pelo paciente pelo WhatsApp (@SemDor, out/2026)

O paciente toca **Remarcar** no lembrete. Até aqui isso só registrava "Não vem — remarcar" e a
recepção tinha de ligar ou escrever. Agora o pedido chega ao **# Recepção dos apps do Clinica**
com os horários livres prontos; a recepção escolhe até 3; o paciente recebe **botões** no
WhatsApp; toca um; e a recepção remarca com **um clique**. O desenho inteiro, com as decisões da
direção, está em `Clinica/docs/semdor-assistente.md` (fase 1). Aqui fica a metade do CRM.

## O que o CRM faz

1. **Busca a fila da clínica** a cada rodada do `ClinicFlowWorker` (15 s):
   `GET /crm/v1/patient/messages`. Cada mensagem é uma oferta (texto + até 3 botões) ou a
   confirmação de remarcado (texto).
2. **Planeja o envio na conversa de WhatsApp do paciente** (`Store.PlanPatientMessage`). O
   número é comparado pela mesma chave da equipe (`StaffPhone.Key`, que repõe o nono dígito).
   Sem conversa, ou com a janela de 24 h fechada, nada sai e a clínica recebe o MOTIVO na
   hora, que aparece no cartão do pedido.
3. **Manda pelo caminho dos envios automáticos** (`ReserveFlowMessage` + o remetente da Meta):
   a mensagem fica na conversa, com a autoria "automation", e a janela é conferida de novo.
4. **Conta o resultado à clínica** (`POST /crm/v1/patient/messages/ack`), uma vez por envio.
5. **O toque num horário** (`"OFERTA 1A2B3C4D 2"`, o id do botão) vira o job `offer-choice`
   na mesma transação da entrada; o worker leva à ponte (`POST /crm/v1/patient/choice`) e
   responde ao paciente o que a clínica devolver ("Recebemos a sua escolha… A recepção confirma
   em seguida").

**A agenda não muda no CRM nem no toque.** Quem remarca é a recepção, no Clinica, depois de
conferir os conflitos de novo. A confirmação ao paciente só sai quando a agenda mudou (regra 3:
a mensagem diz o que a clínica FEZ).

Liga com `CRM_PATIENT_OFFERS_ENABLED=true`. Sem a variável, a fila não é buscada e nada sai;
o toque de um botão antigo ainda vai à clínica, que responde que a oferta não vale mais.

## O que NÃO foi feito

- **Fora da janela de 24 h a oferta não sai.** Falta um modelo aprovado pela Meta para oferecer
  horários; até lá, o cartão mostra "Janela de 24 h fechada" e a recepção segue pela conversa.
- **Texto livre** ("quinta não dá, tem sexta?") não entra neste fluxo: é a fase 2 do @SemDor (IA).
- **SMS**: a oferta é só pelo WhatsApp (botões não existem no SMS).

## 🧑‍💻 UX

- A secretária não precisa trocar de sistema para remarcar quem pediu: o pedido, os horários e
  o clique de remarcar estão no chat dos apps; no CRM ela vê a conversa com o paciente inteira,
  inclusive a oferta e o toque dele.
- O paciente toca dois botões e não digita nada.

## 🛠️ DX

- Um arquivo novo (`PatientOffers.cs`), três métodos no conector e três no contrato (idêntico
  ao do Clinica). O envio reaproveita a fila de jobs e o caminho dos envios automáticos; nenhuma
  regra de agenda aqui.
- Testes: `PatientOffersTests` (oferta como botões uma vez, motivo sem conversa e com janela
  fechada, toque levado à clínica, desligado não busca).

## 🤝 CX

- É o que mais aparece para o paciente: remarcar pelo WhatsApp em dois toques, com a clínica
  respondendo na hora.
- Custo: mensagens dentro da janela de 24 h são gratuitas na Meta.
- Risco: desligado por padrão; só liga depois que a ponte nova estiver no ar.
