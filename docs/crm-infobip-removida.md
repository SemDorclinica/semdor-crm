# A Infobip saiu do CRM (nov/2026)

Decisão do dono: o WhatsApp é **direto pela Meta** (Cloud API, `docs/crm-whatsapp-meta.md`) e o
SMS é pela **Brevo** (API própria, `generic`, `docs/producao-out2026.md`). A clínica não usa a
Infobip para nada, então o código dela saiu inteiro ("função que saiu, sai inteira").

## Antes de apagar: nenhum caminho de produção usava a Infobip

- **WhatsApp em produção é a Meta.** `docs/producao-out2026.md` registra o envio à Meta e os modelos
  aprovados na Meta. O `Settings.Read` já recusava `META_WA_*` junto com `INFOBIP_*`, então a
  produção não podia ter as duas.
- **SMS em produção é a Brevo pelo `generic`.** O formato `{"results":[...]}` que saiu do
  `SmsWebhooks` era o da Infobip. A Brevo não manda esse formato, e o adaptador do webhook de
  resposta da Brevo ainda não existe (`docs/producao-out2026.md`, "o que ficou para depois").
- **Ressalva que não deu para conferir daqui:** o `production.env` real da VPS 2. O exemplo do
  repositório não tem `CRM_INFOBIP_ENV`. Se o arquivo real ainda tiver uma variável da Infobip, a
  partida para com o nome dela (veja abaixo), e o `crm-release.py select` volta para a versão
  anterior quando o `/health/ready` não responde.

## O que saiu

| Onde | O quê |
|---|---|
| `Infobip.cs` | Apagado: `InfobipSender` e `Webhooks` (webhook e recibos da Infobip). A interface `IMessageSender` foi para `MessageSender.cs`. |
| `Program.cs` | A rota `/webhooks/infobip/{kind}`, o `HttpClient` do `InfobipSender` e a liberação da rota no túnel. |
| `Settings.cs` | `BaseUrl`, `ApiKey`, `INFOBIP_*` e `CRM_INFOBIP_ENV`. O WhatsApp fica ligado só com `META_WA_*`. O destinatário de teste do piloto agora é só `META_WA_TEST_RECIPIENT`. |
| `Sms.cs` | `ChannelSender` só com Meta e SMS. Sem a Meta (e fora da demonstração), recusa o envio com uma frase. O SMS deixou de aceitar o formato `results` da Infobip. |
| `RichMessaging.cs` | A lista de modelos é só da Meta. Sem a Meta, a lista vem vazia. |
| `MediaStore.cs` | A mídia recebida é só da Meta (`meta-media:<id>`). A chave `App` da Infobip saiu. |
| Textos | Mensagens de erro e de envio incerto em `ClinicFlow`, `RecallFlow`, `Store` e `Program` dizem "provedor", "Meta" ou "WhatsApp". |
| Ponte (cópia histórica) | O operador `"CRM · Infobip"` virou `"CRM · WhatsApp"`. |
| Ferramentas | `crm-release.py` (sem `CRM_INFOBIP_ENV`), `crm-backup.py`, `iniciar-crm-piloto.ps1` (lê `clinica-crm.env` e ignora `INFOBIP_*`), `production.env.example`, roteiros de revisão `*-jev.py` (lista de arquivos). |
| Documentos | `crm-infobip.md` apagado. README, CLAUDE.md e os documentos de produção, perfil, VPS, implantação, backup, recall e Meta foram atualizados. |
| Testes | Os testes do `InfobipSender` e do webhook da Infobip saíram (o equivalente da Meta está em `MetaCloudTests`). As instalações de teste ligam o WhatsApp por `META_WA_*`. O teste de webhook HTTP usa o `/webhooks/meta` assinado. |

**Rede de segurança nova:** variável `INFOBIP_*` ou `CRM_INFOBIP_ENV` com valor faz a partida
parar com o nome dela (`SmsOnlyInstallationTests.Variavel_da_Infobip_que_sobrou_impede_a_partida_com_o_nome`).
Ignorar a variável em silêncio esconderia, por exemplo, um arquivo de segredos antigo que ainda
guardasse as `META_WA_*`, e o WhatsApp desligaria sem ninguém ver.

## 🧑‍💻 UX

Nada muda na tela da secretária: o WhatsApp já era a Meta. Somem as frases que mandavam
"conferir na Infobip", um lugar a que ninguém da clínica tem acesso. Agora elas dizem "no provedor".

## 🛠️ DX

Um provedor de WhatsApp só. Saíram cerca de 110 linhas de código de produção, uma rota, uma
dependência de configuração e um ramo em cada envio, modelo e mídia. Quem mantém não precisa mais
perguntar qual provedor está ligado. A regra mora no `ChannelSender` (canal) e no `MetaCloudSender`.

## 🤝 CX

Menos superfície em produção: uma rota pública a menos (`/webhooks/infobip`) e nenhuma credencial
de fornecedor que a clínica não contrata. Tem um risco, coberto pela trava: uma variável antiga
no `production.env` impede a partida, e a publicação volta para a versão anterior.

## O que não foi feito (e por quê)

- **Registros históricos não foram reescritos.** Os `docs/*-jev.json` (saídas de revisões passadas)
  e os documentos datados de features (agenda e menu, biblioteca de mensagens, anexos, auditoria,
  IA etc.) ainda citam a Infobip como era na época. Reescrevê-los mudaria o registro do que foi
  decidido. As perguntas dos roteiros `*-jev.py` também ficaram como estavam; só a lista de
  arquivos foi trocada para o `MetaCloud.cs`.
- **A ponte real fica no repositório Clinica.** Aqui só a cópia histórica trocou o operador. O
  `"CRM · Infobip"` gravado pela ponte em produção continua até um PR no Clinica, e os contatos
  antigos continuam com o texto antigo.
- **O `production.env` real da VPS 2 não foi lido** (sem acesso e sem mexer em produção). A
  conferência fica para quem publicar a versão: `grep -i infobip /etc/semdor-crm/production.env`
  deve voltar vazio.
