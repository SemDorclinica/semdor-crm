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
| `GET /api/session` | anônimo devolve `csrf` e o cookie antiforgery; logado devolve `agentId`, `agents`, `inboxes`, `queues`, `sms`, `attachmentsEnabled` | `SessaoDoApp` |
| `POST /api/login/ticket` `{ ticket }` | entra pelo bilhete (ponte `/crm/login/ticket`), cookie 2 h, rate limit `login` | `EntradaDoApp` (`agentId`, `name`) |
| `GET /api/conversations` | o objeto anônimo da linha 246 do `Program.cs` (`Id, Name, Contact, Channel, Sender, Queue, AgentId, Closed, Version, UpdatedAt, LastIncoming, Stage, Priority, PatientId, PatientName, FollowupState, ResumeAt, ClosedAt, waitingSince, deliveryAttention, resolution, awaitingMenu, unread, preview, semdor…`) | `ConversaResumo` — **só o que a tela usa**: `Id, Name, Contact, Channel, Sender, Queue, AgentId, Closed, Version, UpdatedAt, LastIncoming, PatientId, PatientName, Unread, Preview, PreviewDirection, PreviewStatus, AwaitingMenu, DeliveryAttention, Resolution` |
| `GET /api/conversations/{id}` | o `Conversation` inteiro (`Messages`, `Notes`, `Audit`, `Transfers`, `Resolutions`…) | `ConversaCompleta` = `Conversation` como está, documentado campo a campo |
| `POST /api/conversations` `NewConversation(Sender, Contact, Name)` | cria | `ConversaCompleta` |
| `POST /api/conversations/{id}/reply` `Reply(Version, Id, Text, AttachmentId?, Template?, ReplyToId?, …)` | envia; modelo via `TemplateSelection(Name, Language, Parameters)` | `ConversaCompleta` |
| `POST /api/conversations/{id}/notes` `InternalNote(Version, Id, Text)` | nota interna | `ConversaCompleta` |
| `POST /api/conversations/{id}/read` `ReadMarker(IncomingCount)` | marca lida | 204 |
| `POST /api/conversations/{id}/claim` · `/transfer` · `/reopen` `Change(Version, AgentId?, Queue?, Note?)` | assumir, transferir, reabrir | `ConversaCompleta` |
| `POST /api/conversations/{id}/reassign` `Change` | devolver à fila (`AgentId = null`) | `ConversaCompleta` |
| `POST /api/conversations/{id}/close` `ServiceClose(Version, Outcome, Summary, NextStep?, DueAt?, AgentId?)` | encerra com resultado | `ConversaCompleta` |
| `POST /api/conversations/{id}/patient` `PatientLink(PatientId?, Name, Version?)` | liga a ficha conferida | `ConversaCompleta` |
| `POST /api/conversations/{id}/attachments` (multipart) | anexo | `AnexoEnviado(AttachmentId, FileName, Size)` |
| `GET /api/templates/{sender}` | `WhatsAppTemplate[]` (`Name, Language, Status, Text, Parameters, Supported, Reason, Buttons, Category`) | já é record: só entra no arquivo |
| `GET /api/quick-replies` (se a direção confirmar) | respostas rápidas | `RespostaRapida(Id, Title, Text)` |

**Fora do contrato na fase 1** (continuam só no CRM web): `semdor/*`, `booking/*`,
`scheduling/*`, `clinic-context`, `ai-*`, `media/{messageId}` (a tela mostra o anexo pelo nome e
abre pelo link quando a direção pedir).

## 3. O que entregar neste PR

1. **`src/Clinica.Crm/ApiParaOsApps.cs`**: os records da coluna da direita, `sealed record`,
   com comentário de uma linha por campo dizendo o que a tela faz com ele. `GET
   /api/conversations` passa a devolver `ConversaResumo` **sem perder** o que o `app.js` usa:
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
   (`{ conversas: [...], fechadas: ["id", ...], agora: "<ISO>" }`). Sem `desde`, a lista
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

- `SameSite=Strict` dos cookies **não atrapalha** um cliente HTTP (não há navegador); a variável
  `CRM_EMBED_ORIGINS` continua só para a moldura e sai na fase 3.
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

## 7. Depois deste PR

Fase 1 no Clinica (`docs/whatsapp-nativo-implementacao.md`, PRs 1–5). Fase 3 remove daqui o
`modo=recepcao`, o `modo-recepcao.js`, `CRM_EMBED_ORIGINS` e o `ModoRecepcaoHttpTests` — a
entrada por bilhete **fica**.
