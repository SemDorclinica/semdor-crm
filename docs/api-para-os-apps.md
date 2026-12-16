# A API do CRM para os apps da clínica (PR 0 do WhatsApp nativo, out/2026)

> **Contexto.** A direção decidiu que o WhatsApp dentro da Recepção deixa de ser o CRM numa
> moldura (`docs/modo-recepcao.md`) e vira uma **tela nativa Blazor que fala com a API deste
> CRM**. A decisão, o mockup e o roteiro do lado do app estão no repositório Clinica
> (`docs/whatsapp-nativo-na-recepcao.md`, `docs/whatsapp-nativo-implementacao.md`,
> `docs/mockups/whatsapp-nativo/`). Este documento é a metade de cá: **o que a API precisa ser
> para um cliente que não é o nosso front**, e o que entregar antes de o app começar.

## 1. O problema

Hoje `/api/*` é interno: o `app.js` e o Program.cs mudam juntos, e nada acusa quando um campo
some. Um cliente em C# que desserializa a resposta quebra em runtime, na clínica, na segunda de
manhã. O que falta não é rota nova: é **contrato** (records nomeados, teste que trava a forma) e
duas conveniências para um cliente que não roda no navegador.

## 2. O que a tela nativa usa (e não precisa de nada além disto na fase 1)

| Rota | Hoje | Record de resposta a nomear |
|---|---|---|
| `GET /api/session` | anônimo devolve `csrf` e o cookie antiforgery; logado devolve `agentId`, `agents`, `inboxes`, `queues`, `sms`, `attachmentsEnabled` | `AppSession` |
| `POST /api/login/ticket` `{ ticket }` | entra pelo bilhete (ponte `/crm/login/ticket`), cookie 2 h, rate limit `login` | sessão (cookie); depois `GET /api/session` → `AppSession` |
| `GET /api/conversations` | o objeto anônimo da linha 246 do `Program.cs` (`Id, Name, Contact, Channel, Sender, Queue, AgentId, Closed, Version, UpdatedAt, LastIncoming, Stage, Priority, PatientId, PatientName, FollowupState, ResumeAt, ClosedAt, waitingSince, deliveryAttention, resolution, awaitingMenu, unread, preview, semdor…`) | `AppConversationSummary` (os campos que a tela usa; `previewDirection` e `previewStatus` são NOVOS) |
| `GET /api/conversations/{id}` | o `Conversation` inteiro (`Messages`, `Notes`, `Audit`, `Transfers`, `Resolutions`…) | `AppConversation` |
| `POST /api/conversations` `NewConversation(Sender, Contact, Name)` | cria | `AppConversation` |
| `POST /api/conversations/{id}/reply` `Reply(Version, Id, Text, AttachmentId?, Template?, ReplyToId?, …, ContactRecordedByApp)` | envia; modelo via `TemplateSelection(Name, Language, Parameters)`. `ContactRecordedByApp` = o app já gravou o contato no Acompanhamento (o convite da retenção): o CRM não manda o aviso de contato à ponte, senão o mesmo envio conta duas tentativas (decisão da direção, 24/10). Desde nov/2026 ele também abre o caso de retenção: a conversa vai para a fila `Retenção`, com quem enviou (`docs/retencao-conversas.md`) | `AppConversation` |
| `POST /api/conversations/{id}/notes` `InternalNote(Version, Id, Text)` | nota interna | `AppConversation` |
| `POST /api/conversations/{id}/read` `ReadMarker(IncomingCount)` | marca lida | 200 sem corpo |
| `POST /api/conversations/{id}/unread` (sem corpo; `{}` é aceito) | "Marcar como não lida": só para quem pede, a ÚLTIMA recebida volta a contar (`unread = 1`); `400` sem mensagem recebida (§13) | 200 sem corpo |
| `POST /api/conversations/{id}/claim` · `/transfer` · `/reopen` `Change(Version, AgentId?, Queue?, Note?)` | assumir, transferir, reabrir | `AppConversation` |
| `POST /api/conversations/{id}/reassign` `Change` | devolver à fila (`AgentId = null`) | `AppConversation` |
| `POST /api/conversations/{id}/close` `ServiceClose(Version, Outcome, Summary, NextStep?, DueAt?, AgentId?)` | encerra com resultado | `AppConversation` |
| `POST /api/conversations/{id}/patient` `PatientLink(PatientId?, Name, Version?)` | liga a ficha conferida | `AppConversation` |
| `POST /api/conversations/{id}/attachments` (multipart) | anexo | `AppAttachment` |
| `GET /api/templates/{sender}` | `WhatsAppTemplate[]` (`Name, Language, Status, Text, Parameters, Supported, Reason, Buttons, Category`) | já é record: só entra no arquivo |
| `GET /api/workspace` | respostas rápidas e os seis resultados de encerrar (`Store.Outcomes`) | `AppWorkspace` (`quickReplies` e `outcomes`, já em `GET /api/workspace`) |

**Fora do contrato na fase 1** (continuam só no CRM web): `booking/*`,
`scheduling/*`, `clinic-context`, `ai-*`, `media/{messageId}` (a tela mostra o anexo pelo nome e
abre pelo link quando a direção pedir). O `@SemDor` (`semdor/*`) entrou no contrato em 24/10 (§9).

## 3. O que entregar neste PR

1. **`src/Clinica.Crm/ApiParaOsApps.cs`** (JÁ ESCRITO, 24/10 — é a fonte dos nomes): os records da coluna da direita, `sealed record`,
   com comentário de uma linha por campo dizendo o que a tela faz com ele. `GET
   /api/conversations` passa a devolver `AppConversationSummary` **sem perder** o que o `app.js` usa:
   ou o front migra para os mesmos nomes no mesmo PR, ou a rota ganha `?forma=resumo` e a
   antiga continua até o front migrar (prefira migrar: um objeto só).
2. **`tests/ApiParaOsAppsTests.cs`**: para cada rota, sobe o app em memória (como
   `ClinicLoginHttpTests`), chama e desserializa a resposta no record. O teste **falha quando um
   campo que o record declara não vem no JSON** (compare as chaves do JSON com as propriedades
   do record por reflexão). É o teste que trava a forma: campo novo no JSON não quebra (o app
   ignora o que não conhece); campo que some ou muda de nome quebra aqui, não na clínica.
3. **Cópia idêntica** do `ApiParaOsApps.cs` em
   `Clinica/src/Clinica.Application/Modelos/Crm/ContratosDoCrm.cs`, pela regra do
   `ClinicContracts.cs` (campo novo no fim, com valor padrão; namespace diferente, resto igual).
   O PR do CRM e o PR do Clinica que a copia saem juntos.
4. **`GET /api/conversations?desde=<ISO-8601>`** (opcional, barato): devolve só as conversas
   com `UpdatedAt > desde` **mais** os ids das que fecharam desde então
   (`AppConversationsSince`: `{ conversations: [...], closed: ["id", ...], now: "<ISO>" }`). Sem `desde`, a lista
   inteira como hoje. É o que faz a releitura de 7 s da tela custar quase nada.
5. **Documentar o fluxo de entrada para um cliente HTTP** (aqui, §4), porque o antiforgery
   foi desenhado para o navegador.

## 4. Entrar e escrever a partir de um cliente C#

```
1. GET  /api/session                    → cookie antiforgery + { csrf }
2. POST /api/login/ticket               → cabeçalho X-CSRF-TOKEN: <csrf>, corpo { "ticket": "<43 chars base64url>" }
                                          → cookie de sessão (2 h) · 401/409/503 com { error } em pt-BR
3. GET  /api/session                    → { agentId, csrf (novo) , ... }   ← o csrf muda com a sessão
4. escritas                             → cookie de sessão + X-CSRF-TOKEN: <csrf de 3>
5. 401 em qualquer chamada              → volta ao passo 1 com um bilhete novo (o app emite); UMA vez
```

- `SameSite=Strict` dos cookies **não atrapalha** um cliente HTTP (não há navegador). A
  `CRM_EMBED_ORIGINS` da moldura saiu na fase 3 (24/10): o CRM não abre em moldura nenhuma.
- O rate limit `login` vale para o ticket também: a renovação a cada 2 h por usuário cabe com
  folga; **não** entre a cada chamada.
- Toda escrita leva a `Version` da conversa; `409` = alguém mexeu antes: o app relê e mostra.
- Erros: sempre `{ "error": "frase em pt-BR para a tela" }`, nunca stack. Já é assim na maioria
  das rotas (`CrmException`); o teste de contrato confere nas que a tela usa.

## 5. O que NÃO muda

- `AccessPolicy.Conversations(actor, …)`: o app vê o que o membro vê. Quem pode entrar continua
  sendo `ClinicTeamBridge.PodeEntrar` (bit `EditarAgenda` do Clinica), conferido pela ponte.
- Regra 3 (a mensagem diz o que a clínica fez; a secretária revisa e envia), regra 4
  (idempotência pela `Version`), regra 5 (SMS: GSM-7, 3 partes), regra 6 (PARAR nos dois
  canais) — o app chama a mesma API, então herda tudo.
- O CRM web no celular e para a gestão.

## 6. UX · DX · CX

- 🧑‍💻 **UX**: nenhuma mudança visível no CRM web neste PR. Para quem atende pela Recepção, é
  o que torna possível a tela nativa (a conversa e a ficha na mesma janela, sem "Entrar de
  novo").
- 🛠️ **DX**: um arquivo de records, um teste que trava a forma, um parâmetro `desde`. O
  front do CRM passa a consumir os mesmos nomes (um objeto só). A partir daqui, mudar a forma
  de uma resposta é mudar um record, e o teste diz onde dói.
- 🤝 **CX**: zero custo de servidor; a releitura com `desde` **reduz** o tráfego da VPS 2
  quando a tela nativa entrar. Risco: só o de um campo renomeado escapar — é o que o teste
  existe para pegar antes da clínica.

## 7. O que foi entregue (24/10/2026)

- **`GET /api/conversations`** devolve tudo o que `AppConversationSummary` declara: ganhou
  `previewDirection` (`"in"` | `"out"` da última mensagem; `"in"` quando não há mensagem) e
  `previewStatus` (o `Status` dela; `""` sem mensagem). Nada saiu nem mudou de nome: o `app.js`
  lê o mesmo objeto (um objeto só — a linha da web é um superconjunto do record).
- **`GET /api/conversations?desde=<ISO-8601>`** devolve `AppConversationsSince`. `now` é a hora do
  servidor lida ANTES da leitura. Codifique o valor na URL (`Uri.EscapeDataString`); um `+` sem
  codificar, que chega como espaço, também é aceito. Valor inválido: `400` com `AppError`.
  - **Margem de 5 s** (`ListaDesde.Margem`): a resposta inclui também o que mudou até 5 s ANTES
    do `desde`. `Store.Save` carimba `UpdatedAt` antes de a transação confirmar; sem a margem, uma
    escrita confirmada durante a leitura anterior ficaria para trás para sempre. O app junta por
    `Id`, então repetir uma linha não custa nada.
  - **O que carimba `UpdatedAt`**: toda escrita na conversa passa por `Store.Save` — mensagem
    recebida, envio (reserva e resultado), relatório de entrega `delivered`/`seen`/`failed`,
    assumir, transferir (pedido e aceite), encerrar, reabrir, devolver à fila, ligar ficha, nota.
  - **O que NÃO carimba** (lacunas conhecidas; a lista inteira, sem `desde`, corrige): (1) a
    marca de leitura (`read_markers`, por pessoa) — o `unread` zerado noutro aparelho só chega na
    lista inteira (**corrigido em 25/10, §13**: a marca de quem pede volta no `desde` dela); (2) a conversa que SAIU da visão de quem pede (transferida para fila que a
    pessoa não vê) não volta no `desde`, nem em `closed`; (3) o que é calculado na hora sem
    gravar na conversa (`waitingBusinessSeconds`). A etiqueta do `@SemDor` saiu desta lista em 24/10:
    o `desde` a traz pela hora em que ela foi guardada (§9). **O app relê a lista
    inteira ao abrir a tela e de tempos em tempos** (a cada poucos minutos), e usa o `desde` entre
    uma e outra.
- **`tests/Clinica.Crm.Tests/ApiParaOsAppsTests.cs`**: cada rota do §2 chamada pelo app em memória
  (entrada por bilhete, sessão anônima e logada, lista, lista com `desde`, conversa, nova conversa,
  reply de texto/modelo/anexo, notes, read, claim, transfer, reopen, reassign, close, patient,
  attachments, templates, workspace e as respostas de erro). Reprova quando uma propriedade do
  record não vem no JSON (por reflexão, em camelCase, nos aninhados também) e desserializa com
  `JsonSerializerDefaults.Web`. Inclui o teste da identidade do arquivo (SHA-256 igual ao do
  Clinica).
- **Defeito achado pelo teste e corrigido**: `Store.TeamProfiles` (as checagens de gestão de
  reorganizar e de pedir transferência pela gestão) tratava como administrador o PRIMEIRO da lista
  da equipe, também com o login do sistema — enquanto `WorkspaceStore.Team` já usava quem gerencia
  usuários no Clinica. Agora as duas seguem a mesma regra.

**O que NÃO foi feito, e por quê**

- `ApiParaOsApps.cs` não mudou (mesmo SHA-256). Dois comentários dele não batem com o servidor
  e ficam para a próxima troca de contrato, nos dois repositórios juntos: (a) o `AppReply.Id`
  (e o `AppNoteRequest.Id`) é Guid **"D"** (com hífens) — o servidor recusa "N" com `400`; (b) os
  `Status` de saída que o CRM grava são `sending`, `accepted`, `simulated`, `uncertain`,
  `delivered`, **`seen`** (lida) e `failed` — não `queued`/`sent`/`read`. O app desenha o tick por
  esses valores.
- `read` continua `200` sem corpo (o documento dizia `204`): trocar não traz nada e o `app.js`
  já lê assim.
- O `desde` não ganhou campo para "saiu da sua visão" nem para leitura noutro aparelho: seria
  campo novo no contrato e coluna nova em `read_markers`; a releitura inteira periódica resolve
  com zero peça nova.

## 8. Depois deste PR

Fase 1 no Clinica (`docs/whatsapp-nativo-implementacao.md`, PRs 1–5). **A fase 3 aconteceu em
24/10:** saíram daqui o `modo=recepcao`, o `modo-recepcao.js`, o `CRM_EMBED_ORIGINS`, os cookies
`SameSite=None` da moldura e os testes deles (`docs/modo-recepcao.md` ficou como registro). A
entrada por bilhete **fica**. Na VPS 2, a linha `CRM_EMBED_ORIGINS` do `production.env` pode sair:
o CRM novo não a lê mais.

## 9. O @SemDor das secretárias na tela dos apps (24/10/2026)

O mesmo @SemDor do CRM web (`docs/semdor-secretarias.md`) na tela de WhatsApp da Recepção. A IA continua
**só aqui** (a chave da Anthropic fica na VPS 2); o app chama as mesmas rotas, com a sessão do bilhete.

| Rota | Corpo | Resposta (record) | Falhas |
|---|---|---|---|
| `GET /api/semdor/estado` | — | `AppSemDorState(Ligada, Funcionando, UltimoSucessoEm, UltimaFalhaEm, UltimaFalha)` — `UltimaFalha` só traz o motivo para a gestão; para os outros, `"Fale com a gestão."` ou vazio | — |
| `POST /api/conversations/{id}/semdor/sugestao` | `AppSemDorRequest(Rascunho)` — nulo: sugira; texto: revise | `AppSemDorSuggestion(Texto, Modo)` — `"sugestao"` \| `"revisao"` | `409` desligado / paciente ainda não escreveu; `400` passou de 4.096; `502` a IA não respondeu |
| `POST /api/conversations/{id}/semdor/resumo` | `{}` (a rota não lê corpo) | `AppSemDorSummary(Quer, Feito, Falta)` | `409` desligado / sem conversa; `502` |
| `GET /api/conversations` (e `?desde=`) | — | `AppConversationSummary.Semdor` = `AppSemDorTag(Tema, Rotulo, Atencao)` ou nulo | — |

- **O `desde` traz a etiqueta nova.** Ela é guardada FORA da conversa (não muda `UpdatedAt` nem a `Version`)
  e nasce até 20 s depois da mensagem; a conversa volta no `desde` quando a etiqueta foi guardada depois dele
  (`ListaDesde.Mudou(SemDorTriagem, …)`, com a mesma margem de 5 s). O `SemDorTriagemWorker` carimba a hora de
  GUARDAR (antes carimbava o começo da rodada, que podia ficar segundos para trás e cair fora da margem).
- **Some quando a clínica responde**: a resposta carimba `UpdatedAt`, e a linha volta com `semdor` nulo.
- **A IA leva até 30 s** (`SemDorIA`): o app espera 35 s nessas duas rotas, e não as repete no `502` (cada
  pedido é uma chamada paga).
- **Teste**: `ApiParaOsAppsTests` — `SemDor_estado_sugestao_revisao_e_resumo_seguem_o_contrato`,
  `SemDor_desligado_ou_sem_resposta_responde_AppError_com_a_frase_para_a_tela` e
  `Etiqueta_do_SemDor_vem_na_lista_e_no_desde_e_some_quando_a_clinica_responde` (este reprova sem a mudança
  do `desde`: foi conferido tirando-a). SHA-256 do contrato nesta rodada: `84200af2…`; o atual, com o `AppSession.RecordingEnabled` (o
  microfone dos apps só aparece com o conversor de gravações), era `7dc0717ed14a…6642`; com o `AppMessage.Sticker` (a figurinha), é `49d26d079134fede2d2fa122a545c0fed780f55d4725b51e54434c2f22651da3`.

🧑‍💻 **UX** — a secretária tem o ✨, o resumo e as etiquetas também na Recepção, sem abrir o CRM; a etiqueta
chega à lista em até 7 s depois de nascer, não na próxima lista inteira (minutos). 🛠️ **DX** — quatro
records no fim do contrato e um campo com padrão no fim de `AppConversationSummary`; uma linha no `desde`;
nenhuma rota nova. 🤝 **CX** — o custo é o mesmo do CRM web (uma chamada por toque); desligar continua sendo
uma variável na VPS 2, e a tela dos apps some com os botões junto.

## 10. A figurinha (25/10/2026)

Pergunta da direção: *"Figurinhas e fotos de perfis estão inclusos?"*. A Meta manda a figurinha como
`type: "sticker"` (WEBP). O CRM já a guardava como `IMAGE`; agora com a marca:

- `Incoming.Sticker` (só quando a figurinha traz arquivo) → `Message.Sticker`, gravada no JSON da
  conversa; `AppMessage.Sticker` no FIM do contrato, padrão `false`. O `Type` continua `IMAGE`: o app
  antigo segue mostrando a figurinha como foto, então a ordem de publicação não quebra nada.
- A prévia da lista diz **"Figurinha"** (antes, "IMAGE" cru, que o app traduzia para "Foto").
- O CRM web a desenha solta, 128 px, sem o link de abrir (`.message-sticker`); o @SemDor lê
  "[figurinha]".
- **Foto de perfil: não há.** A Cloud API entrega o nome do perfil (`contacts[].profile.name`) e
  nunca a foto. Os apps mostram o retrato da FICHA do Clinica quando a conversa está ligada a uma.

Testes: `MidiaRecebidaTests` (a marca na figurinha e não na foto), `ApiParaOsAppsTests.Figurinha_chega_marcada_na_conversa_e_a_lista_diz_Figurinha`
(gravada, relida e lida pelo contrato) e `SemDorSecretariaTests`.

🧑‍💻 **UX** — a secretária vê a figurinha como no celular, e a lista não chama figurinha de foto.
🛠️ **DX** — uma propriedade em três lugares (entrada, mensagem, contrato) e nenhum tipo novo de mídia.
🤝 **CX** — nada a configurar; o envio de figurinha continua de fora (WEBP 512×512, e a recepção responde com texto).

## 11. A presença do app e a devolução pela dona (25/10/2026)

Decisão da direção: **quem usa só o app conta como conectado** no CRM. Até aqui só o CRM web mandava o
pulso, e para o CRM toda secretária da tela nativa estava "sem sinal": a distribuição automática não lhe
entregava conversa e o painel "responsável sem sinal" da gestão mostrava todo mundo.

| Rota | Corpo | Resposta | Recusa |
|---|---|---|---|
| `POST /api/presence` (já existia; agora no contrato) | `{}` com o `X-CSRF-TOKEN` | `AppPresence(Connected, LeaseSeconds)` — `true`, `120` | `401` sem sessão (depois do logout) |
| `POST /api/conversations/{id}/transfer` com `AgentId` nulo e a MESMA fila | `AppChange(Version, null, Queue, Note)` | `AppConversation` sem responsável, com a nota "Encaminhamento à fila: …" | `403` quem não é a dona nem a gestão; `409` versão velha ou envio em andamento |

- **O contrato ganhou só o `AppPresence`, no FIM do arquivo** (os dois arquivos idênticos; SHA-256
  `ea3d21f73d7e5898a6453b81afbe2f566723f32e08760ad4870f38fd6f2b3c52`). A rota e o `PresenceLease` do
  `ReceptionSessions` não mudaram: o record só dá nome ao JSON que ela já devolvia.
- **Quem pulsa no app** é a janela (o `VigiaDoWhatsApp` do Clinica), a cada 30 s, enquanto a pessoa está
  logada, para quem atende o WhatsApp (perfil Recepção ou Gerente com o bit `EditarAgenda` — `AcessoAoWhatsApp`, a mesma regra que a ponte usa para deixar entrar no CRM) e com o CRM configurado. A saída do app avisa o
  `/api/logout` (que apaga a sessão e, com ela, a presença); o vigia **para antes** e cancela o pulso em voo
  — um pulso atrasado que tomasse `401` entraria de novo pelo bilhete.
- **Devolver à fila é o `/transfer` sem responsável** (o "Transferir" do CRM web: "Atendimento disponível
  para ser assumido pela equipe"). O `/reassign` é o "Reorganizar" da GESTÃO (`ReceptionHandoffs.cs`,
  `403` para a secretária comum) — era por ele que o "Com você → Devolver" dos apps ia, e para quem não é
  admin ou supervisora o botão respondia "Somente a gestão pode reorganizar…". O "Passar o turno" dos apps
  usa a mesma devolução, conversa por conversa.
- **Testes**: `ApiParaOsAppsTests.Pulso_de_presenca_do_app_segue_o_contrato_e_acaba_com_a_saida` (o
  `AppPresence`, a conexão em `TeamConnections` e o `401` depois do logout) e
  `Devolver_a_fila_pela_dona_e_o_transfer_sem_responsavel_e_a_nota_fica`.

🧑‍💻 **UX** — a secretária do app aparece como conectada para a gestão e passa a receber conversas pela
distribuição automática (setor, folga, expediente e limite continuam valendo); o "Devolver" funciona para
quem não é da gestão. 🛠️ **DX** — um record no fim do contrato; nenhuma rota nova no CRM. 🤝 **CX** — um
POST pequeno a cada 30 s por posto logado (o CRM web manda a cada 25 s); ordem de publicação indiferente
(a rota já existia), mas **é uma mudança de operação**: com o app novo, a distribuição automática passa a
contar com as secretárias do balcão.

## 12. A transferência com aceite e o lembrete ligado, no contrato (25/10/2026)

A tela de WhatsApp dos apps prometia o que não acontecia (Clinica, `docs/whatsapp-nativo-implementacao.md` §14):
"Transferir" para uma PESSOA dizia que a conversa passava a ser dela, e o CRM — corretamente — só criava o PEDIDO
"aguardando aceite" (`Store.RequestTransfer`), que ninguém aceitava sem abrir o CRM web. E a mensagem de remarcação
prometia "o lembrete chega na manhã do dia" com o pedido de confirmação automático desligado. O CRM já tinha as
regras; faltava o contrato dizer.

| Campo / record (no FIM, com padrão) | O que é | De onde sai no CRM |
|---|---|---|
| `AppSession.RemindersEnabled` (`false`) | o pedido de confirmação automático está ligado (Automação → Agenda e lembretes). Anônimo: `false` | `/api/session` → `FlowConfig().RemindersEnabled` |
| `AppPendingTransfer(Id, From, To, Note, At)` | o pedido para uma PESSOA que espera o aceite. `From` = quem pediu (`RequestedBy`), `To` = quem recebe, `Note` = o contexto | `Store.PendingTransferOf(c)`: o último `pending` com destino, e só enquanto a conversa está aberta, com o mesmo responsável e a mesma fila de quando ele nasceu (a regra de `ConversationAttention`) |
| `AppConversationSummary.PendingTransfer` (`null`) | o pedido na linha da lista (e no `?desde=`: pedir e decidir carimbam `UpdatedAt`) | `pendingTransfer` na projeção de `/api/conversations` |
| `AppConversation.PendingTransfer` (`null`) | o pedido na conversa e na resposta de toda escrita | `Conversation.PendingTransfer` (calculado; lido do `Transfers`) |
| `AppTransferDecision(Reason)` | o corpo de `POST /api/transfers/{id}/accept · reject · cancel`. Recusar exige 3 a 500 letras | a rota de `ConversationWorkflow` que já existia |
| `AppTransferDecided(ConversationId)` | a resposta da decisão; o app relê a conversa | idem |

O `/transfer` dos apps não mudou de comportamento — só de documentação: com `AgentId` nasce o pedido; sem, a conversa
vai à fila (o "setor") na hora, sem responsável. Repetir a decisão é inofensivo (o CRM já devolvia a mesma resposta).

Testes (`ApiParaOsAppsTests`): `Transferir_para_uma_pessoa_vira_pedido_que_quem_recebe_ve_e_aceita` (o pedido no detalhe,
na lista e no `desde` de quem recebe; recusa sem motivo com `AppError`; aceitar e repetir o aceite),
`Quem_pediu_cancela_quem_recebe_recusa_com_motivo_e_o_setor_passa_na_hora` (403 de quem não pode cancelar) e
`Sessao_diz_se_o_lembrete_automatico_esta_ligado`. **SHA-256 do contrato: `dbbf45cdc079cf755db7d9f39ef3d1c078ed61d28d89901a18d0a7db33cd7ad9`**
(o MESMO arquivo e a MESMA constante no `ContratosDoCrmTests` do Clinica).

**Ordem de publicação:** o CRM primeiro. O app antigo ignora os campos novos (o pedido continua pendurado, como hoje);
o app novo com o CRM antigo lê `pendingTransfer` nulo e `remindersEnabled` falso — não mostra Aceitar nem promete
lembrete, que é o comportamento seguro.

🧑‍💻 **UX** — quem recebe o pedido aceita ou recusa na própria tela da Recepção, e quem pede vê "aguardando o aceite"
em vez de achar que a conversa já passou. 🛠️ **DX** — três campos com padrão, três records no fim e nenhuma rota nova;
a validade do pedido mora num método só (`PendingTransferOf`), o mesmo que a lista e a conversa usam. 🤝 **CX** — nada a
configurar e nada cobrado; a passagem entre pessoas deixa de depender de alguém abrir o CRM no navegador.

**O que NÃO foi feito:** o pedido para uma pessoa de OUTRA fila só aparece na lista de quem a vê (`AccessPolicy`): a
recepção da clínica trabalha numa fila só, e abrir a visão de outra fila para mostrar o convite seria uma regra de acesso
nova. O "setor" dos apps é a fila do CRM (`Settings.Queues`); os setores do menu de atendimento (`TransferRequest.Sector`)
continuam só no CRM web.

**SHA-256 depois da junção das duas rodadas de 25/10 (presença + transferência com aceite):**
`3cf530df4a114518d438eb0cc4098be55cb7a9e0ba916c2aaf6d7a41357ffe02` — os dois arquivos idênticos e a constante igual nos dois testes. Os hashes citados em §11 e §12 são os de
cada rodada antes da junção.

## 13. "Marcar como não lida" (25/10/2026)

A tela de WhatsApp da Recepção ganha, no clique direito de uma conversa, **"Marcar como não lida"**: a secretária
abriu a conversa, não pôde responder agora e quer que ela continue chamando atenção na lista. Até aqui a marca de
leitura de cada pessoa (`read_markers`) só SUBIA (`Store.MarkRead`, `count = MAX(count, n)`).

**O contrato**

```
POST /api/conversations/{id}/unread
Cookie de sessão + X-CSRF-TOKEN: <csrf da sessão>      (como toda escrita, §4)
Corpo: nenhum. Um {} (Content-Type: application/json) também é aceito e ignorado.
```

| Resposta | Quando |
|---|---|
| `200` sem corpo | a marca de QUEM pede passou a ser `recebidas − 1`: na lista dela, `unread = 1` (só a última recebida). Repetir dá o mesmo resultado |
| `400` `AppError` "Não há mensagem recebida para marcar como não lida." | a conversa não tem mensagem recebida (começada pela clínica e o paciente ainda não escreveu) |
| `400` `AppError` "Sessão desatualizada. Recarregue a página." | sem o `X-CSRF-TOKEN` da sessão, ou com um antigo (o antiforgery, como em toda escrita): o app relê `GET /api/session` e repete |
| `401` | sem sessão — volta ao passo 1 do §4 |
| `403` `AppError` | a conversa está fora das filas de quem pede (`AccessPolicy.Require`, o MESMO filtro do grupo `/api` que vale para o `/read`) |
| `404` `AppError` | conversa inexistente |

**O efeito**

- Só a marca de quem pede muda: a das outras pessoas, a `Version` e o `UpdatedAt` da conversa ficam como estavam
  (ninguém toma `409` por causa disso) e **nada entra no histórico** (`Audit`) — como o `/read`, é estado da tela
  de cada pessoa, não fato do atendimento.
- **O próximo `/read` sobe a marca de novo**, como sempre: abrir a conversa (`IncomingCount` = recebidas) zera o
  `unread`. **Por isso o app não chama `/read` para a conversa que acabou de desmarcar** enquanto ela continua aberta
  na tela: desmarcar a conversa aberta fecha a conversa (ou tira a seleção) antes, senão o `/read` automático de
  "conversa aberta" desfaz a ação na hora. (O `markCurrentRead` do CRM web funciona assim; o web não ganhou o menu.)
- **A lista reflete**: `GET /api/conversations` traz `unread = 1` para quem marcou. No `?desde=`, a conversa VOLTA
  para quem marcou: a hora em que a marca de cada pessoa mudou (ler ou desmarcar) é guardada fora da conversa
  (`workspace`, tipo `read-marker-at`, uma linha por pessoa e conversa — `Store.ReadMarkerChanges`) e conta como
  mudança no `desde` dela, com a mesma margem de 5 s (`ListaDesde.MarcaMudou`). Isso também fecha a lacuna (1) do §7:
  a conversa lida ou desmarcada noutro aparelho chega na releitura seguinte. Para as outras pessoas nada volta.
- O app pode (e deve) pôr `unread = 1` na linha local logo depois do `200`, sem esperar a releitura; a próxima
  resposta do `desde` traz o mesmo número.

Testes: `ApiParaOsAppsTests.Marcar_como_nao_lida_conta_a_ultima_so_para_quem_pediu_volta_no_desde_e_abrir_limpa`
(400 sem recebida, `unread = 1` só para a Ana, a direção continua com o dela, `Version` igual, o `desde` da Ana traz
a linha e o da direção não, `/read` zera, CSRF errado não muda a marca); `ProfessionalTests.MarkUnread…` (a marca
dos outros, repetir, sem `Audit`, `/read` sobe de novo, 400 sem recebida); `AccessHttpTests.MutationsRejectKnownHiddenConversationIds("unread")`
(403 na conversa de outra fila, sem criar marca). **`ApiParaOsApps.cs` não mudou** (mesmo SHA-256, `3cf530df…`):
não há record novo — a rota não tem corpo nem resposta, e o `unread` já estava em `AppConversationSummary`.

**Ordem de publicação:** o CRM primeiro. O app novo com o CRM antigo recebe `404` na rota (deve esconder o item do
menu ou dizer "Atualize o CRM"); o app antigo não chama a rota.

🧑‍💻 **UX** — um clique direito e a conversa volta a ter o selo de 1 não lida, só para quem marcou; abrir de novo
limpa, como sempre. 🛠️ **DX** — uma rota, um método no `Store` e uma linha no `desde`; acesso e CSRF vêm do filtro do
grupo, sem regra nova; nenhuma coluna nova (o `DeploymentCheck` confere as colunas de `read_markers`) e nenhum campo
novo no contrato. 🤝 **CX** — nada a configurar e nada cobrado; nada chega ao paciente (a "lida" do WhatsApp que ele
vê não volta atrás — a marca é só da tela da clínica).

**O que NÃO foi feito:** marcar como não lida a partir de uma mensagem do meio da conversa (a marca é uma contagem de
recebidas; "desta mensagem em diante" pediria um corpo com a contagem e não foi pedido); o menu no CRM web (a direção
pediu na Recepção); avisar o paciente de nada — o tick azul que ele vê continua azul.

## 14. A auditoria do atendimento (26/10/2026)

O app do Gerente lê e grava a auditoria (`docs/auditoria-do-atendimento.md`). Só a gestão: `403` com `AppError` para os outros.

| Rota | Corpo | Resposta (record) |
|---|---|---|
| `GET /api/quality/painel?dias=7\|30` | — | `AppQualityPanel` (`AppQualityAgent` por secretária) |
| `GET /api/quality/fila` | — | `AppQualityItem[]` |
| `GET /api/quality/evolucao?semanas=8` | — | `AppQualityTrend` (semanas de segunda a domingo; `AppQualityWeek` por secretária) |
| `GET /api/quality/{id}` | — | `AppQualityDetail` (a conversa, `Fingerprint`, critérios, achados, `Subjects`, histórico — o rascunho do @SemDor tem `ReviewerId = "semdor"`) |
| `POST /api/quality` | `AppQualitySave` | `AppQualityReview` · `409` conversa mudou / outra versão salva · `400` validação |

Teste: `ApiParaOsAppsTests.Auditoria_painel_fila_detalhe_e_avaliacao_seguem_o_contrato`. SHA-256 do contrato com estes records:
`f21ecf2fce1ce31fe4f6ee465f35b25fa277f68fa74b9146ddb942f237d7ffae`.

## 15. "CRM com cara de WhatsApp", parte 1: reações, etiquetas, ★, fixar e "escrevendo" (24/11/2026)

Aprovado pelo dono em 24/11 (propostas v3 e v4; plano em `Shared/Clinica/crm-ux/IMPLEMENTACAO.md`, frente F2). O que
depende da Meta foi conferido na documentação oficial da Cloud API em 24/11/2026:
`.../messages/reaction-messages`, `.../webhooks/reference/messages/reaction` e `.../typing-indicators`
(`developers.facebook.com/documentation/business-messaging/whatsapp/`).

| Rota | Corpo | Resposta |
|---|---|---|
| `POST /api/conversations/{id}/react` | `AppReact(MessageId, Emoji)` — emoji vazio tira | `AppConversation` · `400` não é emoji ou é reação · `404` mensagem · `409` fora da janela de 24 h, mais de 30 dias, importada do celular ou enviada ainda sem confirmação da Meta · `502` a Meta não confirmou |
| `GET /api/labels` | — | `AppLabel[]` (as quatro de partida — Agendar, Convênio, Retorno, Novo paciente — enquanto a gestão não salvar nenhuma) |
| `POST /api/labels` | `AppLabelSave(Id?, Name, Archived, Version)` — só a gestão (`403`) | `AppLabel[]` · `409` nome repetido / 20 ativas / outra pessoa mudou |
| `POST /api/conversations/{id}/labels` | `AppConversationLabels(Labels)` — exatamente estas, até 10 | `AppConversation` · `400` etiqueta desconhecida |
| `POST /api/conversations/{id}/messages/{messageId}/star` | `AppStar(Starred)` | `AppConversation` |
| `GET /api/pins` · `POST /api/conversations/{id}/pin` | — · `AppPin(Pinned)` | `AppPins(ConversationIds, Max = 3)` · `409` já tem 3 |
| `POST /api/conversations/{id}/typing` (`{}`) · `GET …/typing` · `POST …/typing/stop` | — | `AppTyping(Agents)` — quem MAIS escreve agora · stop: 200 sem corpo |

**Campos novos** (todos no FIM do record, com padrão — o app antigo e o CRM antigo convivem):

- `AppSession.PatientTyping`: o "digitando…" ao paciente está ligado (`CRM_WA_TYPING_INDICATOR=true` com a Meta ligada).
- `AppConversationSummary.Labels` (ids de `AppLabel`) e `Pinned` (QUEM pede fixou).
- `AppMessage.Reactions` (`AppReaction(Emoji, AgentId, FromPatient, At)`), `ReactionTo` e `Starred`.
- `AppConversation.Labels` e `Typing` (ids de quem escreve, inclusive quem pediu — a tela tira a si mesma).

**Como as reações funcionam:**
- **Do paciente.** Chegam pelo webhook (`type: reaction`; sem o campo `emoji` = tirou) e entram em `Reactions` da mensagem
  reagida, uma por paciente. A mensagem "Reagiu com 👍" continua na conversa, com `ReactionTo` apontando a reagida: o app
  ANTIGO mostra o texto como hoje; o novo a esconde e desenha o emoji no balão.
- **Da clínica.** Uma por mensagem (a regra do WhatsApp): reagir de novo troca, e o emoji vazio tira. Não vira mensagem na
  conversa nem conta como resposta. Pela Meta, só sai **dentro da janela de 24 h** (é mensagem de atendimento) e em mensagem
  de **até 30 dias** (erro `131009` depois disso). A reação só gera o status `sent`: não há "entregue" nem "lida".
- **O id da Meta (wamid).** O CRM agora guarda o id que a Meta dá a cada mensagem enviada (`Message.ProviderId`, da resposta
  do envio ou do recibo). A reação e a CITAÇÃO precisam dele: antes desta mudança, citar uma mensagem da própria clínica
  mandava à Meta o nosso id, que ela não conhece. Mensagens enviadas antes desta versão ganham o wamid no próximo recibo; as
  que já não recebem recibo ficam sem ele, e reagir a elas responde `409`.

**"Escrevendo" e "digitando…":**
- **Para a equipe ("Fulana está escrevendo…").** O app pulsa `POST …/typing` a cada ~3 s enquanto a pessoa digita; cada pulso
  vale 6 s, em memória (reiniciar o CRM esquece). `GET …/typing` e `AppConversation.Typing` dizem quem escreve.
- **Para o paciente ("digitando…").** Com `CRM_WA_TYPING_INDICATOR=true`, o pulso também pede à Meta o indicador, no máximo
  uma vez a cada 20 s por conversa, com o id da última mensagem do paciente dentro da janela de 24 h. ⚠️ A Meta faz isso
  **marcando a mensagem do paciente como lida** (ele vê os ✓✓ azuis) e o indicador some com a resposta ou em 25 s. Por isso
  vem **desligado**: ligar é decisão da clínica.

**Ordem de publicação:** o CRM primeiro. O app novo com o CRM antigo recebe `404` nas rotas novas (esconda o recurso) e os
campos novos com o valor padrão; o app antigo ignora os campos novos.

Testes: `RecursosDaConversaTests` (Meta e Store) e `ApiParaOsAppsTests.Reacao_etiquetas_estrela_fixar_e_escrevendo_seguem_o_contrato`.
SHA-256 do contrato com estes records: `36d80c379a762579ef51d83780fcbdec2a3bedf2969889bdf4244036c1d717b6`.

🧑‍💻 **UX** — a secretária reage, etiqueta, marca ★ e fixa sem sair da conversa, e vê quando uma colega já está escrevendo
para o mesmo paciente (evita duas respostas). Recusa da Meta vira frase que diz o que fazer.
🛠️ **DX** — um arquivo novo (`RecursosDaConversa.cs`: `Store` e `WorkspaceStore` parciais e as rotas, ligadas por UMA linha
no `Program.cs`). Sem tabela nem coluna nova: etiquetas da conversa e ★ ficam no documento da conversa; as etiquetas da
clínica e as fixadas, na tabela `workspace` (`label`, `pins`). Etiqueta, ★ e fixar não sobem a `TeamVersion`: não
derrubam o envio de quem está escrevendo.
🤝 **CX** — nada é cobrado: reação, indicador de digitação e leitura são grátis na Meta. O "digitando…" ao paciente fica
desligado até a clínica decidir, porque ele marca a mensagem como lida.

**O que NÃO foi feito:**
- **Reagir a mensagem importada do celular.** Ela não tem o envio da Meta pelo CRM; reaja pelo celular.
- **Etiquetas do WhatsApp Business do celular.** A coexistência não as sincroniza.
- **★ por pessoa.** A ★ é da conversa, para toda a equipe, porque ajuda quem pega a conversa depois.
- **"Escrevendo" no CRM web.** Fica para a F4.
- **"Marcar como não lida".** Já existia (§13); nada mudou.

## 16. "CRM com cara de WhatsApp", parte 2: endereço, contato do médico, serviços e enviar mais tarde (24/11/2026)

Frente F2 do mesmo plano (§15). Na documentação oficial da Meta, conferida em 24/11/2026:
- `.../messages/location-messages`: latitude e longitude obrigatórias; nome e endereço opcionais.
- `.../messages/contacts-messages`: só `name.formatted_name` é obrigatório; com `wa_id`, o cartão mostra "Conversar".
- `.../messages/send-messages`: localização e contato são mensagens de atendimento, ou seja, **só dentro da janela de 24 h**; fora dela, só modelo.

| Rota | Corpo | Resposta |
|---|---|---|
| `GET /api/share` | — | `AppShareOptions(Location?, Contacts, Services)`: o que o clipe oferece |
| `POST /api/share/location` · `/contacts` · `/services` (só a gestão) | `AppLocation` · `AppContactCard` · `AppService` (Id vazio cria) | `AppShareOptions` · `400` campo inválido, telefone fora do formato ou **preço no texto do serviço** |
| `POST /api/share/services/{id}/image` (multipart, só a gestão; `remove=true` tira) · `GET …/image` | um arquivo de imagem | `AppShareOptions` · a imagem |
| `POST /api/conversations/{id}/share` | `AppShare(Version, Id, Kind = "location" \| "contact" \| "service", ItemId?)` | `AppConversation`; a mensagem vem com `Type` `LOCATION`/`CONTACTS` (e `Location`/`SharedContact`), `IMAGE` (serviço com imagem) ou `TEXT` · `409` não configurado ou fora da janela |
| `POST /api/conversations/{id}/scheduled` | `AppSchedule(Id, Text, At, AttachmentId?, Template?)` | `AppConversation` com `Scheduled` · `400` horário fora de 1 min a 30 dias · `409` texto livre depois do fim da janela (a frase diz até que horas) ou 20 agendadas |
| `POST /api/conversations/{id}/scheduled/{scheduleId}/cancel` | — | `AppConversation` · `403` quem não agendou e não é da gestão · `409` já saiu |

**Campos novos:** `AppMessage.Location` e `SharedContact` e `AppConversation.Scheduled` (`AppScheduledMessage`: `State` "agendada" | "enviando" | "enviada" | "cancelada" | "falhou", com `Error` e `MessageId`).
Records novos: `AppLocation`, `AppContactCard`, `AppSharedContact`, `AppService`, `AppShareOptions`, `AppShare`, `AppSchedule`, `AppScheduledMessage`.
O app antigo mostra a mensagem de localização ou de contato pelo `Text` ("📍 Nome — endereço", "👤 Nome — Acupuntura").

**Como sai:**
- **Endereço, contato e serviço** saem como RESPOSTA de quem clicou, pelo mesmo `Store.Reserve/Complete` do Enviar. Valem a janela de 24 h, a idempotência pelo `Id`, o "todos escrevem" e a trilha.
- **O serviço** vai como imagem com legenda (`*Título*` + texto) ou só como texto, sem preço (decisão do dono). O CRM recusa "R$ 150" no cartão.
- **O agendado** sai a cada volta de 30 s (`EnviosAgendadosWorker`), como RESPOSTA de quem agendou, pelo mesmo `RichMessaging.Prepare` → `Reserve` → envio → `Complete`. Recusa do provedor ou da regra vira **"falhou"**, com a frase na conversa e na trilha, e nunca é repetida sozinha.
- **A janela de 24 h é conferida duas vezes:** ao agendar, porque a recusa às 3 da manhã ninguém veria, e de novo ao enviar.

Testes: `EnviosDaClinicaTests` e `ApiParaOsAppsTests.Endereco_contato_servico_e_agendamento_seguem_o_contrato`.
SHA-256 do contrato com estes records: `ea2746491e5018a0ee4649210dc94ebb69ca8201a080335327e3831b82f869c0`.

🧑‍💻 **UX** — o clipe ganha Endereço, Contato e Serviços: um clique e o paciente recebe o mapa, o cartão do médico ou o
serviço, sem a secretária digitar endereço. "Enviar mais tarde" fica visível na conversa, com quem agendou e um "Cancelar".
🛠️ **DX** — um arquivo (`EnviosDaClinica.cs`: configuração, envio, agendamento e o trabalhador) e duas linhas no
`Program.cs`. Nenhuma regra de envio nova: tudo passa por `Reserve/Complete`. Sem tabela nova: configuração e índice dos
agendamentos ficam na `workspace` (`share-*`, `scheduled`); o detalhe do agendamento, na conversa.
🤝 **CX** — nada é cobrado à parte: endereço, contato e serviço são mensagens de atendimento, grátis dentro da janela. O
modelo agendado é cobrado como qualquer modelo. Sem a gestão configurar, o clipe não mostra endereço, contato nem serviços.

**O que NÃO foi feito:**
- **Agendar endereço, contato ou serviço.** Só texto, anexo ou modelo; os outros saem na hora.
- **Repetir um agendado que falhou.** A pessoa vê a frase e envia ou reagenda.
- **Agendamento recorrente.** Não foi pedido; os lembretes da agenda continuam na automação.
- **Localização pelo endereço digitado.** O CRM não consulta mapa: a gestão informa latitude e longitude.

## 17. "CRM com cara de WhatsApp", parte 3: opções do @SemDor, transcrição, tentar de novo e saudação (24/11/2026)

Última parte da frente F2 (§15 e §16).

| Rota | Corpo | Resposta |
|---|---|---|
| `POST /api/conversations/{id}/semdor/opcoes` | — | `AppSemDorOptions(Options)`: de 2 a 3 respostas curtas para as pílulas; a escolhida vai para o CAMPO · `409`/`502` com as frases da sugestão |
| `POST /api/conversations/{id}/messages/{messageId}/transcribe` | — | `AppConversation` com `AppMessage.Transcript` · **hoje sempre `409` "A transcrição de áudio está desligada neste CRM."** |
| `POST /api/conversations/{id}/messages/{messageId}/retry` | `AppRetry(Version, Id)` (Id novo) | `AppConversation`; a nova vem com `RetryOf` = a original · `409` não falhou, incerta há menos de 10 min ou já reenviada · `400` mensagem da automação |
| `GET /api/greeting` · `POST /api/greeting` (só a gestão) | — · `AppGreeting(Enabled, Text, Version)` | `AppGreeting` · `409` versão velha · `400` texto fora de 5 a 700 |

**Campos novos:** `AppSession.TranscriptionEnabled`, `AppMessage.Transcript` e `AppMessage.RetryOf`.

**Transcrição de áudio: desligada, e por quê.**
- **A IA do @SemDor não ouve áudio.** É a API da Anthropic, e a documentação oficial (`platform.claude.com/docs/en/api/messages`,
  lida em 24/11/2026) só aceita blocos de texto, imagem e documento. Não há rota de transcrição.
- **Para ligar, a transcrição precisa de OUTRO provedor de fala-para-texto.** Isso tem custo por minuto e manda a voz do paciente
  a um terceiro: é transferência de dado sensível (LGPD), decisão do dono antes do código.
- **O que já está pronto:**
  - o contrato e a rota;
  - a interface `ITranscricaoDeAudio`, onde o provedor escolhido entra como uma classe;
  - a `TranscricaoDeDemonstracao`, com texto fictício, para o Design SemDor ver a tela.
- **Em produção é a `TranscricaoDesligada`:** `TranscriptionEnabled` vem falso e a tela não mostra o botão.

**"Tentar de novo".** É um envio NOVO, com Id novo e o mesmo conteúdo: texto, anexo, modelo, citação, localização ou contato.
Passa pelo mesmo `Prepare → Reserve → envio → Complete` do Enviar, então valem a janela de 24 h, o "todos escrevem" e a trilha.
- **Incerta:** só depois de 10 min, porque antes disso ela pode ainda chegar, e repetir mandaria duas vezes.
- **Automática:** mensagem da automação (menu, lembrete) não se reenvia por aqui.
- **Anexo:** o `Prepare` exige que quem reenvia seja quem anexou.

**Saudação.** É a do menu, a primeira mensagem ao paciente que escreve, com o liga/desliga do menu; a validação é a do `SaveFlow`.
⚠️ **"Fora do horário" não entrou:** o expediente da recepção **saiu do CRM em out/2026, por pedido da direção** (`ReceptionOperations.cs`:
"a recepção atende sem horário no CRM"). Religar a mensagem fora do expediente desfaz essa decisão. Fica com a Jade e o dono.

Testes: `ExtrasDaConversaTests` e `ApiParaOsAppsTests.Opcoes_transcricao_tentar_de_novo_e_saudacao_seguem_o_contrato`.
SHA-256 do contrato com estes records: `b8d15aecf5df03b6e99351d04ff9d2a5a5a1a50c6474e4ab13ff3bc4fe131fcb`.

🧑‍💻 **UX** — as sugestões viram 2 ou 3 pílulas curtas, um toque para o campo, e a secretária revisa e envia. O "!" da mensagem
que falhou ganha "Tentar de novo", sem copiar e colar, e a original some do "!" quando a nova sai.
🛠️ **DX** — um arquivo (`ExtrasDaConversa.cs`) e duas linhas no `Program.cs`. As opções entram como método com
implementação padrão no `ISemDorSecretaria`, então quem não sabe sugerir responde "não respondeu" e ninguém quebra. A regra das
opções (2 a 3, curtas, sem repetidas) mora em `OpcoesDoSemDor`, com teste.
🤝 **CX** — as opções custam uma chamada à IA, como a sugestão de hoje. A transcrição não custa nada enquanto desligada; o
custo e o provedor ficam para o dono decidir.

**O que NÃO foi feito:**
- **Provedor de transcrição.** É decisão do dono: custo e LGPD.
- **"Fora do horário".** O expediente saiu em out/2026; ver acima.
- **Reenvio automático.** Continua proibido (regra 8 do CLAUDE.md).

## Caixa única do WhatsApp (dez/2026)

Decisão em [`crm-caixa-unica.md`](crm-caixa-unica.md).

| Rota | Mudança |
|---|---|
| `GET /api/greeting` · `POST /api/greeting` | `AppGreeting` ganhou `Options` (`AppGreetingOption[]?`, no fim, padrão `null`): as opções da saudação, na ordem em que o paciente as vê |
| `GET /api/conversations` | `preview`, `semdor`, `previewDirection` e `previewStatus` passam por cima da mensagem automática que veio depois do paciente (`VitrineDaLista`) |

**Record novo:** `AppGreetingOption(Label, LabelId)`. `Label` é o nome da opção no WhatsApp, e `LabelId`
é a etiqueta que a escolha grava na conversa (`setor-<opção>`). A Recepção usa os dois para montar
um chip por opção e filtrar pelas etiquetas da conversa.

**A prévia da lista.** A automação (saudação, "encaminhado para…") escreve depois do paciente. Sem esse
ajuste, a linha mostraria a automação, com a seta "out", e pareceria respondida. Agora:
- quando a última mensagem humana é do paciente, a linha mostra a mensagem dele, com a seta "in";
- quando quem escreveu por último foi a recepção, nada muda.

A mensagem automática nunca conta como resposta.

Testes: `ApiParaOsAppsTests.Saudacao_traz_as_opcoes_e_a_lista_mostra_o_paciente_depois_da_automatica` e
`VitrineDaListaTests`. SHA-256 do contrato: `31331f2b0084bdf5f68cfa649eabebc1e7f7f6d92acfafdb05cda0c76f7df34f`.

🧑‍💻 **UX**: a secretária vê o rótulo completo de cada opção e sabe pela linha quem espera resposta.
🛠️ **DX**: um campo no fim de um record e um record novo no fim do arquivo; a regra da prévia mora em `VitrineDaLista`.
🤝 **CX**: sem custo nem mensagem nova; uma leitura a menos para a tela, que não precisa adivinhar as opções pelas etiquetas.

## A trava da conversa (dez/2026)

Pedido do dono: "Duas pessoas diferentes não podem responder a mesma conversa." A regra, decidida por ele e que não se
negocia aqui:

1. A conversa fica com quem **digitou** (o pulso de "escrevendo") ou **enviou** por último ao paciente.
2. A trava dura **15 minutos** depois da última atividade dessa pessoa; cada atividade renova os 15 minutos.
3. **Ninguém fura**: não há "Assumir", "Responder mesmo assim" nem exceção de perfil, nem para a gestão.
4. Quem não tem a trava lê a conversa e escreve **nota interna**; nada vai ao paciente.
5. Solta antes dos 15 minutos só quando **quem tem a trava** marca **Resolvido**.
6. Saudação, lembretes e @SemDor (as automáticas) não tomam nem respeitam a trava; mensagem do paciente não a solta.
7. Não volta dono permanente, transferência nem turno.

| Rota | Mudança |
|---|---|
| `POST …/{id}/reply` · `…/share` · `…/messages/{messageId}/retry` · `…/react` | 409 `AppLockedError` quando a trava é de outra pessoa; senão toma ou renova a trava |
| `POST …/{id}/scheduled` | 409 `AppLockedError` (agendar confere, não toma); o disparo passa pela mesma reserva e falha com a frase se, na hora, a trava for de outra pessoa |
| `POST …/{id}/typing` | toma ou renova a trava; `AppTyping.Lock` traz a de outra pessoa (e aí nada é tomado) |
| `GET …/{id}/typing` · `GET …/{id}` · `GET /api/conversations` (e `?desde=`) | `Lock` (`AppConversationLock?`) **só quando a trava é de OUTRA pessoa** |
| `POST …/{id}/resolved` | `Resolved: true` de quem tem a trava a solta |
| `POST …/{id}/notes` | nada muda: a nota passa sempre |

**O 409.** `AppLockedError(Error, Code, Lock)`, com `Code = "conversa-travada"` (estável) e `Error` = a frase pronta,
"Ana está respondendo esta conversa. Libera às 14:32 se parar de responder." (primeiro nome; a hora é a de São Paulo,
arredondada para cima ao minuto). O CRM é publicado ANTES dos apps: o app antigo lê só o `error` e mostra a frase como
está no envio de texto; nos outros caminhos (anexo, endereço, reação, reenviar, agendar) ele ainda trata todo 409 como
"Alguém mexeu nesta conversa" e relê — nada sai, e a frase certa chega com o app novo.

**Onde mora.** `TravaDaConversa.cs`. A trava é decidida **dentro da mesma transação do envio** (`Store.Reserve`, antes da
versão): de dois envios ao mesmo tempo, o segundo encontra a trava do primeiro e toma 409. Ela fica na tabela `workspace`
(`kind = 'conversation-lock'`), e não numa tabela nova: o `DeploymentCheck` recusa tabela desconhecida, e o rollback para a
versão anterior precisa abrir o mesmo banco. Sobrevive a reiniciar o CRM. A caixa web do próprio CRM respeita a mesma trava
(a faixa no lugar do campo, `SituacaoDaConversa.trava`).

**Quem é quem.** Com `CRM_CLINIC_LOGIN`, o `AgentId` é o login do sistema da clínica (`UsuarioSistema.Login`): cada
pessoa com o próprio login tem a própria trava. Duas pessoas que entram com o MESMO login são, para o CRM, uma pessoa só,
e a trava não as separa.

Testes: `TravaDaConversaTests` (Store: os caminhos de envio, a nota, o relógio, o Resolver, a corrida com duas instâncias,
a trava que sobrevive a recarregar o Store, as automáticas) e `TravaDaConversaHttpTests` (as rotas, o `Lock` só para quem
não tem a trava, a lista e o `?desde=`). SHA-256 do contrato: `0551ab08cdff67eafd3a2bfe9f26da5ffa0a586f6ca03b05d887538e0ff85f65`.

🧑‍💻 **UX**: a secretária que chega numa conversa que a colega está respondendo vê quem é e até quando, e pode deixar nota.
Não existe mais a mensagem dupla ao paciente. Quem tem a trava não vê nada de diferente.
🛠️ **DX**: um arquivo (`TravaDaConversa.cs`), uma chamada dentro do `Reserve`, um campo no fim de três records e um record
novo; sem tabela nova nem migração.
🤝 **CX**: o paciente recebe uma resposta, não duas; sem custo de SMS a mais. O risco é o login compartilhado (acima).
