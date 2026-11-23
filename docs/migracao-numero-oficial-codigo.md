# Migração para o número oficial em coexistência — o que muda no CÓDIGO (nov/2026)

**Contexto.** O dono vai trocar o WhatsApp do CRM do número novo atual para o **número oficial** da
clínica, que hoje está no app WhatsApp Business de um celular, em **coexistência**: o mesmo número no
app do celular e na Cloud API, ligado pelo Cadastro incorporado (v4). Ele é Tech Provider aprovado desde
20/11/2026. Este documento é só a parte de **código**; as regras da Meta (o que cada campo do webhook
traz, prazos, limites) estão com o Arquiteto de Automação. O que aqui depende dessas regras está marcado
como **(confirmar com a pesquisa)**. Nada foi alterado em produção; só dados fictícios.

## 1. Onde o webhook da Meta entra hoje, e o que falta

### Onde entra

| Peça | Arquivo:linha | O que faz |
|---|---|---|
| Verificação (GET) | `src/Clinica.Crm/Program.cs:572` | `hub.mode`/`hub.verify_token` → `MetaWebhooks.Verificar` |
| Recebimento (POST) | `src/Clinica.Crm/Program.cs:575-603` | corpo até 1 MB, assinatura `X-Hub-Signature-256`, `Parse`, `StaffWhatsApp.Separar`, `Store.Receive`, `Store.Receipts` |
| Leitura do envelope | `src/Clinica.Crm/MetaCloud.cs:107-136` | **só `field == "messages"`** (linha 117); **só o `phone_number_id` configurado** (linha 119); `messages` → `Incoming`; `statuses` → `Receipt`; lote > 200 recusa (linha 134) |
| Cada mensagem | `src/Clinica.Crm/MetaCloud.cs:138-190` | `from` = paciente, `to` implícito = `o.Sender`; tipos texto, botão, interativo, mídia, reação, localização, contato; tipo desconhecido vira "veja no celular da clínica" |
| Gravação | `src/Clinica.Crm/Store.cs:170-205` (`Receive`) | deduplica em `incoming(sender, message_id)`; acha ou cria a conversa por **`(sender, contact)`**; grava como mensagem **de entrada**; liga "precisa responder", reabre, cancela IA, roda os fluxos (retorno, retenção, confirmação, PARAR) e o roteamento |
| Tabelas | `src/Clinica.Crm/Store.cs:22-23` | `conversations UNIQUE(sender,contact)` e `incoming PRIMARY KEY(sender,message_id)` |

Hoje um `smb_message_echoes` (ou `history`, ou `smb_app_state_sync`) que chegasse **seria descartado
calado** pela linha 117: nada quebra, e nada aparece.

### (a) `smb_message_echoes` — a mensagem mandada pelo celular entra como enviada pela clínica

O que falta:

1. **Ler o campo.** Em `MetaWebhooks.Parse`, aceitar `field == "smb_message_echoes"` com o mesmo filtro
   de `phone_number_id`, lendo `value.message_echoes[]`. Nelas o `from` é o número da clínica e o `to` é
   o paciente (confirmar com a pesquisa) — o inverso do `Mensagem` atual. Precisa de uma terceira lista
   de retorno, `Ecos`, para não misturar com `Mensagens`.
2. **Gravar como SAÍDA, sem rodar fluxo nenhum.** Um `Store.ReceberEcos` novo, separado do `Receive`, na
   mesma transação e na mesma tabela `incoming`:
   - deduplica pelo id da mensagem (a Meta repete webhook);
   - acha ou cria a conversa `(sender, to)`;
   - grava `Message { Direction = "out", AgentId = "celular", Status = "sent" }` com o texto ou a mídia
     (reaproveitando o `switch` de tipos do `Mensagem`, que hoje assume entrada);
   - **não** liga "precisa responder", **não** roteia, **não** roda PARAR, confirmação, retenção nem IA:
     o texto é da clínica, não do paciente (um eco "PARAR" ou "SIM" não pode virar opt-out nem
     confirmação). Isto é o que mais importa: passar eco pelo `Receive` atual seria o defeito mais caro.
   - **marca a conversa como respondida**: `FollowupState` sai de "needs-reply", a espera humana para
     (`StartHumanWait`), e o modo IA é cancelado — alguém respondeu pelo celular.
   - registra na trilha "Respondida pelo celular da clínica".
3. **Edição e apagar.** Hoje não há leitura de edição nem de apagar nem para o paciente (cairia na frase
   "tipo que o CRM ainda não mostra"). Falta, para eco **e** para entrada (confirmar com a pesquisa o
   formato: tipo `edit`/`revoke` com o id da mensagem original):
   - `Message` ganha `EditedAt` e `DeletedAt` (campos novos no JSON da conversa, padrão nulo — a
     conversa é guardada como documento em `conversations.data`, então não há migração de tabela);
   - o Store procura a mensagem pelo id dentro da conversa e marca; apagar **não apaga** o texto do
     histórico do CRM (o registro da clínica fica, com o selo "apagada no WhatsApp"), edição guarda o
     texto anterior.
   - a tela (CRM e a aba WhatsApp da Recepção no Clinica, pelo contrato `ApiParaOsApps`) mostra os selos
     — campo novo no fim do record, com padrão, para não quebrar o contrato.
4. **Testes:** eco de texto e de mídia; eco repetido não duplica; eco "PARAR"/"SIM" não aciona fluxo; eco
   tira o "precisa responder"; edição e apagar de mensagem existente e de mensagem desconhecida.

### (b) Sincronização de histórico e de contatos depois do onboarding

Os dois chegam como campos próprios do webhook (confirmar nomes e formato com a pesquisa:
`history` e `smb_app_state_sync`), pedidos depois do onboarding pela chamada
`POST /{phone-number-id}/smb_app_data` (até 24 h depois de ligar).

O que falta:

1. **Histórico** (até 6 meses de conversas do celular, nos dois sentidos):
   - `Parse` lê `field == "history"` para uma lista própria (`Historico`), com o sentido de cada mensagem;
   - um `Store.ImportarHistorico` **que não aciona nada**: grava as mensagens com a data original,
     entrada e saída, deduplicadas pela mesma tabela `incoming`, **sem** reabrir conversa, sem
     "precisa responder", sem fluxo, sem roteamento, sem IA, sem aviso no sino. Conversa criada pela
     importação nasce **encerrada**;
   - limites: o endpoint recusa corpo > 1 MB (`Program.cs:579`) e `Parse` recusa lote > 200
     (`MetaCloud.cs:134`). Os blocos do histórico podem passar disso (confirmar com a pesquisa); o campo
     `history` precisa de teto próprio, e o processamento deve ir para fila (o webhook responde à Meta na
     hora, como o `StaffWhatsApp` já faz) para não estourar o tempo de resposta;
   - mídia antiga: só o id; baixar sob demanda, como hoje (`meta-media:`), sabendo que o id pode ter expirado;
   - **decisão do dono antes de ligar:** importar 6 meses de conversas do celular traz pessoas que não
     são pacientes e conversas pessoais do aparelho. O Cadastro incorporado permite recusar o
     compartilhamento do histórico. Recomendação: importar só se a recepção precisar do passado no CRM;
     senão, recusar e começar limpo (o celular continua com o passado).
2. **Contatos:** `Parse` lê o campo de contatos; o Store só **atualiza o nome** de conversas que já
   existem e que estão com o número no lugar do nome. **Não cria conversa** a partir de contato (a
   agenda do celular não é lista de pacientes — regra "o telefone não é identidade").
3. **Testes:** histórico em blocos, repetido, fora de ordem; nenhum fluxo disparado; conversa importada
   encerrada; contato que não tem conversa não cria nada.

## 2. Trocar de número: variáveis e onde o código assume um número fixo

### As variáveis

| Variável | Muda? | Observação |
|---|---|---|
| `META_WA_PHONE_NUMBER_ID` | **sim** | o id do número oficial no painel |
| `META_WA_SENDER` | **sim** | o número oficial com DDI, só dígitos |
| `META_WA_WABA_ID` | só se o número entrar noutra WABA | os modelos aprovados são da WABA (`RichMessaging.cs:42` lista por ela); entrar na mesma WABA preserva os modelos |
| `META_WA_TOKEN` | provavelmente não | o token do usuário do sistema continua valendo se a WABA é a mesma e o usuário tem acesso a ela; com WABA nova, gerar token com acesso a ela (o Cadastro incorporado devolve um `code` que vira token de integração — confirmar com a pesquisa se é o caso de uma WABA do próprio Tech Provider) |
| `META_WA_APP_SECRET`, `META_WA_VERIFY_TOKEN` | não | são do app, não do número |
| `META_WA_API_VERSION` | conferir | o código tem padrão **`v21.0`** (`MetaCloud.cs:22` e `:41`); produção usa `v25.0` pela variável. Os campos de coexistência exigem versão recente — manter a variável explícita |

Além das variáveis: assinar no painel do app os campos novos do webhook (`smb_message_echoes`, `history`,
`smb_app_state_sync`) e conferir a WABA em `subscribed_apps` (confirmar com a pesquisa). Sem isso o
código novo não recebe nada.

### Onde o código assume UM número — e o que acontece na troca

1. **A conversa é chave `(sender, contact)`** (`Store.cs:22`, `:130`, `:180`; `ClinicalDispatch.cs:31`).
   O `sender` gravado em cada conversa é o `META_WA_SENDER` de hoje. **Trocar só a variável parte o
   histórico em dois**: o paciente que escrever ao número oficial cria uma conversa nova, e a antiga
   fica presa no número velho.
2. **`KnownSender`/`SendRestriction`** (`Settings.cs:56` e `:72`) recusam remetente que não está nas caixas
   configuradas. Depois da troca, **responder numa conversa antiga falha** ("O número de origem não está
   configurado nesta instalação").
3. **Uma caixa só em produção** (`Settings.cs:122-126`): produção exige exatamente um número
   (`Inbox(meta.Sender, "WhatsApp 1")`).
4. **`Parse` filtra pelo `phone_number_id`** (`MetaCloud.cs:119`): depois da troca, o que chegar ao número
   velho é **descartado calado** (não há resposta nem registro).
5. **Deduplicação** `incoming(sender, message_id)` (`Store.cs:23`) e a chave da equipe `"staff:" + sender`
   (`StaffWhatsApp.cs:69`): seguem funcionando com o sender novo; o histórico de dedup do velho só deixa
   de ser consultado (inofensivo).
6. **WhatsApp da equipe** responde e avisa pelo `settings.Meta.Sender` (`StaffWhatsApp.cs:138`, `:158`,
   `:174`): passa sozinho para o número oficial — ver o risco no item 3.
7. **Modelos** buscados por `rich.Templates(c.Sender)` (`ClinicConnector.cs:261`, `:277`, `:295`): se a WABA
   mudar e o modelo não existir nela, o lembrete e o aviso de marcação **não saem** — o fluxo procura o
   modelo pelo nome e não acha.
8. `CRM_CLINICAL_SENDER` (`ClinicalDispatch.cs:137`), se estiver preenchido com o número velho, precisa
   mudar junto.
9. A Recepção (Clinica) recebe as caixas pela API (`ApiParaOsApps`) — não guarda o número; muda sozinha.

### O que fazer no código para a troca

- **Migração do `sender`** (um comando de manutenção, com cópia do banco antes e teste): `UPDATE
  conversations SET sender = <oficial> WHERE sender = <velho>` e o mesmo no `incoming`, conferindo antes
  que não há conversa do mesmo contato já criada no número oficial (`UNIQUE(sender,contact)`); se houver,
  juntar as mensagens na mais antiga. Assim cada paciente continua com UMA conversa, com todo o
  histórico. Alternativa sem migração: aceitar o sender velho como "apelido" do novo em `KnownSender` e
  nas buscas — mais código espalhado, mais risco; não recomendado.
- **O número velho por um tempo** (opcional): aceitar um segundo `phone_number_id` (variável nova, ex.
  `META_WA_PHONE_NUMBER_ID_ANTERIOR`) só para responder uma vez por contato, por N dias, "Este número
  mudou: fale com a Clínica SemDor pelo (DDD) número oficial" (texto da clínica, dentro da janela de 24 h
  de quem escreveu) e registrar na conversa do número oficial. Sem isso, quem escrever ao número velho
  depois do corte fica sem resposta (a linha 119 descarta).

## 3. Riscos no código com a coexistência

- **Resposta dupla (celular e CRM).** Os dois veem a mesma mensagem do paciente e os dois podem responder.
  Sem o eco (item 1a), o CRM nem sabe que o celular respondeu: a conversa continua "precisa responder" e a
  secretária responde de novo. Com o eco: a conversa sai de "precisa responder", a mensagem do celular
  aparece no histórico, e convém um selo "respondida pelo celular há N min" no topo da conversa e no sino,
  para quem estiver digitando no CRM. O código não consegue impedir duas pessoas ao mesmo tempo; a
  regra de operação (quem responde o quê) é da clínica.
- **WhatsApp da equipe (`StaffWhatsApp`).**
  - O médico escreve ao número oficial: a pergunta também aparece no **celular da recepção**, e a resposta
    do sistema (enviada pela API) também aparece lá (confirmar com a pesquisa) — dado de agenda e de
    paciente visível a quem pega o aparelho. O `Separar` (`StaffWhatsApp.cs:58-72`) só olha mensagens de
    entrada; não há nada a fazer no código para esconder do celular.
  - O **eco** de algo que a recepção mandar pelo celular **a um número da equipe** não pode virar conversa
    de paciente: `ReceberEcos` precisa aplicar o mesmo filtro de equipe pelo **destinatário** (`to`), e o
    `Separar` não pode tratar eco como pergunta da equipe (senão o sistema responderia a si mesmo).
  - Recomendação: manter o WhatsApp da equipe **no número atual** (o "novo", que fica livre) e deixar só os
    pacientes no oficial. Exige suporte a dois números no código (o de pacientes e o da equipe) —
    hoje `Settings` só aceita um; esforço abaixo.
- **Lembretes das 06:00.** Saem do número oficial e **aparecem no celular** (a recepção vai ver o lote todo
  de manhã). As respostas (botão "SIM"/"Não vou") chegam aos dois; o CRM grava a confirmação pela ponte, e
  alguém no celular pode responder de novo à mão. Também: nenhum limitador de envio explícito foi achado
  no código (os workers mandam em sequência, um `await` por mensagem); o número em coexistência tem teto de
  vazão (o pedido cita 20 msg/s — confirmar com a pesquisa). Falta um limitador simples no `MetaCloudSender`
  (`MetaCloud.cs:228-290`) para o lote não esbarrar no teto.
- **PARAR.** Continua sendo lido só da mensagem de **entrada** (`RecallFlow.cs:141`), e precisa continuar
  assim: eco com a palavra "PARAR" (a recepção explicando ao paciente como sair) **não** pode gravar opt-out.
  Por outro lado, o paciente que escreve PARAR também aparece no celular, e quem estiver no celular pode
  continuar mandando mensagem a ele — o opt-out do CRM só bloqueia o que o CRM envia (recall e marketing,
  `Store.cs:278`, `ClinicalDispatch.cs:42`). Vale avisar a recepção.
- **Janela de 24 h** (`Store.cs:280`): conta a partir da última mensagem do paciente (`LastIncoming`). O eco
  não pode mexer nela (não é mensagem do paciente); o histórico importado também não.

## 4. Esforço (horas de desenvolvimento, com teste)

| Item | Horas |
|---|---|
| Eco (`smb_message_echoes`): leitura, `ReceberEcos` sem fluxos, marcar respondida, filtro de equipe pelo destinatário | 6–8 |
| Edição e apagar (eco e entrada), selos na tela do CRM e no contrato da Recepção | 4–6 |
| Selo "respondida pelo celular" no CRM e no sino | 3–4 |
| Histórico: leitura, fila, teto de tamanho, importação sem fluxos, conversa encerrada | 8–12 |
| Contatos: só atualizar nome de conversa existente | 2–3 |
| Troca de número: comando de migração do `sender` com junção de conversas, documentação do corte | 3–4 |
| Número velho por um tempo: segundo `phone_number_id` e resposta única de "mudamos" | 4–6 |
| WhatsApp da equipe num número separado (dois números no `Settings`, envio e webhook) | 8–12 |
| Limitador de vazão no envio | 2–3 |
| **Total** | **≈ 40–58 h** |

O mínimo para ligar com segurança é **eco + troca de número** (≈ 10–12 h): sem o eco, o CRM perde o que o
celular responde e a recepção responde duas vezes; sem a migração, o histórico se parte.

## UX · DX · CX

- 🧑‍💻 **UX** — com o eco, a secretária vê no CRM o que foi respondido pelo celular e não responde de novo;
  com a migração do `sender`, cada paciente continua com uma conversa só. Sem eles, o dia da troca vira
  conversas duplicadas e respostas em dobro.
- 🛠️ **DX** — a regra nova fica em dois lugares: a leitura (`MetaWebhooks.Parse`, três listas novas) e a
  gravação (`Store.ReceberEcos` e `Store.ImportarHistorico`, separados do `Receive` de propósito, para nenhum
  fluxo de paciente rodar sobre texto da clínica). Tudo testável com envelopes fictícios, como os testes de
  `MetaCloudTests` já fazem.
- 🤝 **CX** — a clínica fala com o paciente pelo número que ele já conhece. Os riscos de operação (o celular
  vendo o WhatsApp da equipe e os lembretes, duas pessoas respondendo) são de decisão da clínica; o código
  reduz, mas não elimina.

## O que este documento NÃO cobre

- As regras e os formatos exatos da Meta (campos, prazos, limites, `subscribed_apps`, troca do `code`
  pelo token) — com o Arquiteto de Automação. Onde o código depende deles está marcado.
- A ordem do corte e a janela (homologação, rollback) — decisão de operação, fora deste recorte de código.
- Nenhuma linha de código foi escrita; nenhuma variável de produção foi lida ou alterada.
