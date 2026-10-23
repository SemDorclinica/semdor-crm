# SMS, confirmações, retornos e recuperação no CRM (out/2026)

Pedido da cliente: o CRM é a **mesa de trabalho das secretárias**. Delas saem envio, marcação,
remarcação, cancelamento e consulta da agenda, sem trocar para o sistema Clinica. O SMS serve
para o paciente dizer se vem ou não. Quem não responde, a equipe liga. Os pedidos de retorno e
os leads existem para **recuperar o paciente para a clínica**. **Nada de marketing**: o pedido
é "coisas simples, mas funcionais".

Este documento descreve o que foi entregue no código, como ligar e o que ainda depende de
homologação. Não declara implantação em produção.

## 1. O que existe agora

| Peça | Onde | O que faz |
|---|---|---|
| Canal SMS na caixa de entrada | `Sms.cs` (`SmsChannel`, `SmsSender`, `ChannelSender`) | SMS vira uma conversa como qualquer outra: fila, responsável, transferência, notas, conclusão e auditoria. Remetente reservado `sms`. |
| Envio por canal | `ChannelSender : IMessageSender` | Respostas, menus, avisos, recall e envios do Clínico escolhem o fio pelo canal da conversa. Nenhum fluxo antigo mudou de assinatura. |
| Texto sem acento | `SmsChannel.ToGsm`, `Segments`, `Prepare` | O que sai (e fica gravado) é GSM-7: 160 caracteres por parte. Até 3 partes. A mesma regra de `Clinica.Domain.TextoSms`. |
| Provedores | `SmsOptions` / `SmsSender.Build` | Zenvia, Twilio e API própria (JSON). Desde a fase 3 Recepção×CRM (23/10/2026) **o CRM é o único que manda SMS**: o lembrete de SMS do Clinica e a configuração de provedor de lá saíram. **A Infobip não é usada para SMS.** |
| Respostas e entrega | `POST /webhooks/sms/incoming` e `/webhooks/sms/reports` | Zenvia, Twilio (formulário) e formato genérico. Mesma autenticação Basic dos webhooks do WhatsApp. |
| PARAR único | `ApplyRecallResponse` | PARAR/SAIR/STOP por WhatsApp **ou** SMS suspende marketing e convites de retorno do número nos dois canais. |
| Pedidos de retorno | `Callbacks.cs`, página **Retornos e recuperação** | Quem pede para a clínica ligar: prazo, responsável, tentativas, resultado e conferência na agenda. |
| "Me liga" automático | `Store.RequestsCallback` | "LIGAR", "me liga", "pode me ligar?", "retorno"… em qualquer canal abre o pedido e avisa o paciente uma vez. |
| Leads (site, telefone, indicação) | `POST /webhooks/leads` (`X-CRM-Lead-Token`) | Formulário do site cria contato (origem, campanha, etiqueta `lead`) e pedido de retorno. Nada é enviado ao paciente. |
| Recall por SMS | `RecallConfig.Channel` = `whatsapp`, `sms` ou `whatsapp-sms` | Convite de retorno por SMS, ou WhatsApp com SMS quando o modelo não existe ou a entrega falha. |
| Envios do Clínico por SMS | `ClinicDispatch.Channel = "sms"` | Texto sem PDF; mesmo opt-out e mesma fila. |
| **Sem resposta → ligar** | `Store.PlanUnansweredConfirmations` | Lembrete enviado (WhatsApp do CRM ou SMS do Clinica) e sem resposta a 12 h do horário abre um pedido de retorno "Não respondeu à confirmação", com prazo na próxima janela útil. Um pedido por horário. Se o paciente responder antes da ligação, ele se fecha sozinho. |
| **Agenda, marcar e cancelar na conversa** | `ClinicBooking`, `ClinicScheduling`, ponte do Clinica | A secretária consulta a agenda e marca (reserva de 5 min, depois confirmar com o paciente). Também remarca e **cancela com motivo**, tudo pela ponte do Clinica. Ver `agenda-na-conversa.md`. |
| Indicadores | `GET /api/callbacks/summary` | Por origem e por campanha: pedidos, contato feito, agendaram, horário na agenda, conversão e tempo até a 1ª ligação. |

## 2. Como liga

1. **Provedor de SMS** (variáveis do ambiente ou do arquivo de credenciais do CRM):
   - Zenvia: `CRM_SMS_PROVIDER=zenvia`, `CRM_SMS_TOKEN`, `CRM_SMS_FROM`.
   - Twilio: `CRM_SMS_PROVIDER=twilio`, `CRM_SMS_ACCOUNT`, `CRM_SMS_TOKEN`, `CRM_SMS_FROM`.
   - API própria: `CRM_SMS_PROVIDER=generic`, `CRM_SMS_ENDPOINT` (HTTPS), `CRM_SMS_TOKEN`,
     opcionais `CRM_SMS_AUTH_HEADER` e `CRM_SMS_BODY` (com `{telefone}`, `{mensagem}`, `{remetente}`, `{id}`).
2. **Respostas dos pacientes**: no provedor, apontar o SMS recebido para
   `https://HOST/webhooks/sms/incoming` e o relatório de entrega para `https://HOST/webhooks/sms/reports`,
   com o mesmo usuário/senha Basic dos webhooks do WhatsApp (Twilio: `https://crm:SENHA@HOST/...`).
3. **Formulário do site** (opcional): `CRM_LEAD_TOKEN` com pelo menos 24 caracteres. O site envia
   `POST /webhooks/leads` com o cabeçalho `X-CRM-Lead-Token` e o corpo
   `{"name","phone","reason","campaign","source","consent","preferred":"morning|afternoon|any"}`.
   ⚠️ O token **não** pode ficar no JavaScript da página pública: o envio sai do servidor do site
   (ou de um Worker), nunca do navegador do visitante.
4. **Recall**: em Configurações → Recall, escolher o canal do convite e conferir o texto do SMS
   (precisa de `{nome}` e PARAR; o contador mostra as partes).

Sem `CRM_SMS_PROVIDER` o canal fica desligado e tudo funciona como antes.

## 3. As decisões, com a comparação

### 3.1 SMS como conversa, e não como "disparo" à parte

| Opção | 🧑‍💻 UX | 🛠️ DX | 🤝 CX |
|---|---|---|---|
| Tela de disparo de SMS separada | a recepção alterna de tela para responder | segundo fluxo de envio, segunda auditoria | resposta do paciente cairia num lugar que ninguém olha |
| **Conversa do canal SMS na mesma caixa de entrada** (escolhida) | mesmo atendimento, selo "SMS" na lista | um roteador (`ChannelSender`); fluxos existentes ganham SMS sem mudar | o paciente que só tem SMS é atendido igual ao do WhatsApp |

### 3.2 Qual provedor

| Opção | 🧑‍💻 UX | 🛠️ DX | 🤝 CX |
|---|---|---|---|
| Infobip para SMS (proposta anterior) | — | — | **recusada pela direção**: a clínica não vai usá-la |
| Um provedor para o CRM e outro para o lembrete do Clinica | o paciente recebe SMS de dois remetentes | duas credenciais | duas faturas |
| **O MESMO provedor do lembrete do Clinica (Zenvia, Twilio ou API própria)** (escolhida) | um remetente que o paciente reconhece | os dois sistemas aceitam os mesmos três | um contrato |

### 3.2-A Quem não responde à confirmação

| Opção | 🧑‍💻 UX | 🛠️ DX | 🤝 CX |
|---|---|---|---|
| Só o selo "Não confirmou" na agenda (como era) | a secretária precisa lembrar de olhar e ligar | nada novo | o horário vazio aparece na hora, sem tempo de remanejar |
| Mandar um segundo SMS automático | nenhum trabalho | um envio a mais | paga duas vezes e insiste com quem já ignorou o primeiro |
| **Pedido de retorno a 12 h do horário, fechado sozinho se o paciente responder** (escolhida) | aparece na fila de ligações com prazo, sem ninguém precisar lembrar | uma função sobre o snapshot que já existe, com teste | a vaga é salva ou remanejada a tempo, sem custo de SMS |

O pedido só se fecha sozinho quando nasceu **só** do silêncio e ninguém o tocou. Se ele foi
somado a um "me liga" ou já tem tentativa, ele é trabalho de uma pessoa e continua aberto.

### 3.3 "Me liga" vira pedido de retorno, não tarefa genérica

| Opção | 🧑‍💻 UX | 🛠️ DX | 🤝 CX |
|---|---|---|---|
| Criar `CrmTask` | some entre as outras tarefas | nada novo | não mede conversão |
| **Entidade própria com tentativas, prazo e resultado** (escolhida) | fila "Retornos e recuperação", atrasados primeiro, botão Ligar (`tel:`) | `CallbackRequest` no `workspace`, versão otimista | conversão por origem/campanha e conferência na agenda da clínica |

Regras: um pedido aberto por telefone (pedir de novo soma, não duplica — e não paga outro SMS de
aviso); ligação sem resposta reagenda para a próxima janela útil (mínimo 2 h, só dias úteis 8h–18h,
respeitando manhã/tarde); "sem contato" exige ao menos uma tentativa; três tentativas sem contato
sugerem mandar mensagem em vez de insistir.

### 3.4 "Agendou" é o que a pessoa diz; "na agenda" é o que a clínica registra

O resultado "Agendou" é marcado por quem ligou. Ao lado, o CRM procura na agenda sincronizada do
Clinica um horário marcado para o mesmo telefone a partir da data do pedido ("Na agenda"). Os dois números
aparecem separados: o segundo **não prova** que a ligação causou a marcação.

### 3.5 Fallback do recall WhatsApp → SMS

Só em falha **definitiva** (recusa do provedor, entrega não concluída ou modelo indisponível),
nunca em envio incerto (o paciente pode ter recebido). Um único SMS por convite, sem consumir o
limite diário, e nunca para telefone fixo ou para quem pediu PARAR.

### 3.6 O nome de quem manda SMS

SMS não traz nome. O CRM usa a ficha de contato e, depois, a agenda e a base de recall da clínica;
se o telefone é compartilhado (mais de um nome), fica sem nome — escolher um seria afirmar algo
que o sistema não sabe.

## 4. Coordenação com o Clinica

- O **lembrete de 24h por SMS** continua no Clinica (`LembreteSmsService`). O CRM não manda
  lembrete de consulta por SMS, para não duplicar mensagem e custo.
- A **ponte que se instala** é a do repositório Clinica, `src/Clinica.Crm.Bridge`
  (ver `docs/integracao-crm-agenda-confirmacoes.md` de lá), compilada com as regras atuais da
  agenda. A cópia desta pasta é histórica, só para regressão.
- O **registro do recall** volta ao Clinica com o canal (`RecallNotice.Channel = "sms"`) e a
  ponte o grava como `CanalContato.Sms`.
- **Marcar, consultar e cancelar pela equipe** usam as rotas `/crm/v1/booking/*` e
  `/crm/v1/appointments/cancel` da ponte. Marcar liga com `CRM_BOOKING_ENABLED=true`. Remarcar e
  cancelar ligam com `CRM_SCHEDULING_ENABLED=true`, nas duas pontas.
- **CANCELAR e REMARCAR** respondidos no WhatsApp chegam à agenda como "Não vem — remarcar"
  (o mesmo selo da resposta pelo link do SMS); o horário só é cancelado sozinho com
  `CRM_CANCEL_ENABLED=true` na ponte. O paciente recebe a frase do que a clínica de fato fez:
  "cancelado", ou "nossa equipe vai falar com você para remarcar". REMARCAR abre um único pedido
  humano e não manda segunda mensagem.
- O PARAR do CRM vale para o número no CRM; preferências de comunicação do Clinica continuam
  sendo o consentimento da ficha (o recall só considera quem tem consentimento vigente).

## 5. O que fica para depois

- Status de entrega de Zenvia e Twilio (eles devolvem o próprio identificador; hoje registramos
  "aceito"). A API genérica atualiza entrega.
- Discador/telefonia integrada (a ligação sai pelo `tel:` do aparelho).
- Marketing ou campanha promocional: **fora do escopo do CRM, por decisão da direção**.

## 6. Validação

`SmsChannelTests`, `CallbackTests`, `SmsHttpTests` (.NET) e `tests/callbacks.test.cjs` (JS) cobrem
formato dos provedores, webhooks, GSM, idempotência, janela, opt-out cruzado, recall por SMS e
fallback, pedidos de retorno, leads, permissões por fila e indicadores. Bancos temporários e
transporte falso; nenhum envio real.

## 7. UX · DX · CX

- 🧑‍💻 **UX**:
  - A secretária trabalha numa tela só. Da conversa ela consulta a agenda, marca, remarca e
    cancela, sem abrir o Clinica.
  - Quem não respondeu à confirmação chega à fila de ligações sozinho.
  - O selo diz o canal da conversa, e o contador mostra as partes do SMS antes de enviar.
- 🛠️ **DX**:
  - Um roteador de envio, um módulo de SMS e um de retornos.
  - As regras de agenda continuam no Clinica, atrás da ponte, testadas lá.
  - Nenhum fluxo antigo mudou de contrato.
- 🤝 **CX**:
  - O custo por parte do SMS é visível e contido (sem acento, até 3 partes, aviso único).
  - Um provedor de SMS para os dois sistemas.
  - Uma ligação a tempo salva a vaga que ficaria vazia.
  - Nada é enviado sem configuração, e o paciente sai de tudo com um PARAR.
