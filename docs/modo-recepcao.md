# Modo Recepção: o CRM dentro do app da Recepção (out/2026)

> ⛔ **Encerrado na fase 3 do WhatsApp nativo (24/10/2026, decisão da direção).** A aba WhatsApp
> da Recepção passou a ser uma tela nativa do app que fala com `/api/*`
> (`docs/api-para-os-apps.md`). Saíram daqui o `?modo=recepcao`, o `modo-recepcao.js`, o
> `CRM_EMBED_ORIGINS` (o CRM não abre em moldura nenhuma: `frame-ancestors 'none'`), os cookies
> `SameSite=None` da moldura, o `ModoRecepcaoHttpTests` e o `modo-recepcao.test.cjs`. **Fica a
> entrada por bilhete** (`POST /api/login/ticket`): é por ela que a tela nativa entra. O texto
> abaixo é o registro de como a moldura funcionava.

> Fase 1 da unificação Recepção × CRM, pedida pela direção para **reduzir ao máximo as
> redundâncias** entre os dois sistemas. A metade do Clinica (a aba "WhatsApp", o bilhete e a
> ponte) está em `Clinica/docs/crm-na-recepcao.md`.

## O que muda

A Recepção ganha a aba **WhatsApp**, que abre este CRM numa moldura, em `/?modo=recepcao`:

- **Entra sem senha.** O app emite um bilhete de uso único (60 s, só o hash no banco da
  clínica) e o põe no fragmento da URL (`#entrada=…`). O `modo-recepcao.js` tira o bilhete da
  barra de endereço antes de tudo e o troca pela sessão em `POST /api/login/ticket`. Quem
  confere é a ponte (`/crm/login/ticket`), com a MESMA regra de quem pode entrar
  (`ClinicTeamBridge.PodeEntrar`). Bilhete recusado não é erro: aparece o login de sempre, com
  a frase.
- **Uma porta por pergunta.** No modo Recepção somem **Agenda**, **Meu dia**, **Relacionamento**
  e o **sino de avisos de confirmação**. A Recepção já tem a agenda, o Acompanhamento e o sino
  que conta os mesmos avisos (`AvisosDeConfirmacaoService`). O resto (conversas, assumir,
  transferir, modelos, Recall, Envios, Contatos, Configurações) fica igual.
- **Fora da moldura nada muda.** No celular e no navegador comum o CRM é o de sempre,
  inclusive o Relacionamento (decisão da direção).

## Configuração

| Variável | Valor | Efeito |
|---|---|---|
| `CRM_EMBED_ORIGINS` | `https://0.0.0.0` (a origem do `BlazorWebView` dos apps) | `frame-ancestors` passa a aceitar só essa origem, e os cookies de sessão e de CSRF passam a `SameSite=None` (dentro da moldura o CRM é "outro site"). |

Sem a variável: `frame-ancestors 'none'` e cookies `Strict`, exatamente como antes. A origem é
conferida na partida (só `https`, sem caminho). O CSRF continua barrado pelo cabeçalho
`X-CSRF-TOKEN`, que toda escrita exige; `SameSite=None` não abre escrita sem ele.

## UX · DX · CX

- 🧑‍💻 **UX**: a recepcionista não alterna mais entre o app e o navegador nem digita outra senha.
  A barra da aba explica onde ficaram Agenda, Relacionamento e confirmações. Se a sessão do CRM
  vencer (2 h), "Entrar de novo" emite outro bilhete. Bilhete vencido ou ponte fora do ar: o
  login normal aparece com a frase.
- 🛠️ **DX**: são três peças novas: `wwwroot/modo-recepcao.js` (funções puras, com
  `tests/modo-recepcao.test.cjs`), a rota `POST /api/login/ticket` (que divide o
  `EntrarComoMembro` com o login por senha) e `Settings.EmbedOrigins`. O contrato novo
  `ClinicTicketLogin` entrou no fim de `ClinicContracts.cs`, idêntico ao do Clinica. Testes:
  `ClinicLoginHttpTests` (bilhete bom, vencido, sem CSRF) e `ModoRecepcaoHttpTests` (CSP,
  cookie, origens inválidas).
- 🤝 **CX**: nenhum custo novo de servidor. Sem a variável, o risco é zero (tudo como antes); com
  ela, só o app da clínica pode emoldurar o CRM.

## Fase 2: escrever pela Recepção e o contato de volta (out/2026)

- **O pedido da Recepção.** Os botões "Escrever no WhatsApp" do Clinica (Acompanhamento, Retornos,
  Confirmações, horário da agenda e ficha) levam à aba com `#entrada=…&abrir=<json>&vez=N`.
  - Com a página já aberta, chega só o fragmento. O `modo-recepcao.js` escuta o `hashchange` antes
    do roteador e o para; entra com o bilhete e relê a sessão (o CSRF muda com ela).
  - Em seguida, `reception.js escrever` abre ou começa a conversa (WhatsApp da clínica, ou SMS
    quando o WhatsApp está desligado) e deixa o texto como rascunho.
  - A ficha escolhida no Clinica é ligada **só se a conversa ainda não tem ficha**: a da mãe que
    divide o celular com o filho nunca é trocada (regra 5).
- **O contato de volta ao Acompanhamento.** Mensagem enviada por alguém da equipe (aceita pelo
  provedor) numa conversa com ficha vira o job `contact-notice` (`RelationshipContact.cs`, um por
  conversa por dia). O conector o manda à ponte (`/crm/relationship/contact`).
  - Ponte fora do ar: o job volta para a fila.
  - Ponte antiga (409): fica `blocked`, e a gestão pode repetir pela tela de Operação.
  - Mensagem automática (lembrete, recall, menu) não conta: o recall já tem o registro dele.

### UX · DX · CX da fase 2

- 🧑‍💻 **UX**: a recepcionista sai do Acompanhamento direto para a conversa certa, com a mensagem
  pronta. Não registra mais à mão que escreveu.
- 🛠️ **DX**: uma rota na ponte e um tipo de job novo, que entrou nas mesmas listas do
  `recall-notice` (retentativa, recuperação, saúde da operação). Testes:
  `modo-recepcao.test.cjs` (pedido, hashchange, uso único) e `RelationshipContactTests`. O
  contrato `ClinicContactNotice` foi para o fim de `ClinicContracts.cs`.
- 🤝 **CX**: tudo sai pelo número oficial. Publicar a ponte antes do CRM evita jobs bloqueados à
  toa.

## O que NÃO foi feito, e por quê

- **O número de não lidas no item "WhatsApp" do menu da Recepção.** O sino da Recepção já avisa
  ("Atenção no WhatsApp"). Um contador no menu pediria outra leitura periódica do CRM.
- **Aviso do sistema (Notification) dentro da moldura.** O navegador não deixa uma moldura de
  outra origem pedir essa permissão; o toque do sino e o toast continuam.
- **Recall, SMS e autorização no termo do BSV** (fase 3) ficam num PR próprio.
