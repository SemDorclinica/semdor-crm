# WhatsApp pela API oficial da Meta (Cloud API)

O CRM falava com o WhatsApp só pela Infobip. Agora fala também **direto com a Meta**, pela
Cloud API. O provedor é **um por instalação**: as variáveis `META_WA_*` ligam a Meta, as
`INFOBIP_*` ligam a Infobip, e as duas juntas são recusadas na partida.

## O que faz

- **Recebe** pelo webhook `/webhooks/meta`:
  - texto;
  - respostas de botão e de lista (o id vai ao fluxo, o título aparece na conversa);
  - imagem, documento, vídeo, áudio e figurinha.
- **Mídia recebida** guarda o id da Meta (`meta-media:{id}`). Ao abrir o anexo, o CRM pede o endereço temporário à Graph API e baixa com o token. O token só vai para a CDN da Meta (`*.fbsbx.com`, `*.facebook.com`, `*.whatsapp.net`).
- **Envia** pela Graph API (`/{phone_number_id}/messages`):
  - texto;
  - modelo (corpo, documento no cabeçalho e botões de resposta rápida);
  - menu interativo (botões ou lista);
  - mídia por link;
  - resposta a uma mensagem.
- **Relatórios** de entregue, lido e falhou casam com a mensagem pelo **nosso id**. A Meta gera o próprio `wamid` e não aceita o nosso, então ele viaja em `biz_opaque_callback_data` e volta em cada status.
- **Segurança:**
  - O GET de verificação só devolve o `challenge` com o token certo.
  - O POST só é aceito com `X-Hub-Signature-256` válida (HMAC-SHA256 do corpo com a chave secreta do app). A Meta não manda senha Basic.
  - Mensagem de outro número da mesma conta é ignorada.

## Configurar

1. No `production.env` da VPS 2, preencha as variáveis abaixo **e apague as `INFOBIP_*`**:
   - `META_WA_TOKEN`: token **permanente** de um usuário do sistema no Business Manager, com `whatsapp_business_messaging` e `whatsapp_business_management`.
   - `META_WA_PHONE_NUMBER_ID`: o "Identificação do número de telefone" do painel. Não é o número.
   - `META_WA_SENDER`: o número com DDI, só dígitos.
   - `META_WA_VERIFY_TOKEN`: invente um valor (`openssl rand -hex 24`).
   - `META_WA_APP_SECRET`: em Configurações do app › Básico › Chave secreta do app.
2. Publique a versão nova do CRM e reinicie.
3. No painel da Meta, em **Configurar webhooks**:
   - URL de callback: `https://avisos.clinicasemdormacae.com.br/webhooks/meta`
   - Verificar token: o mesmo `META_WA_VERIFY_TOKEN`
   - Clique em **Verificar e salvar** e depois assine o campo **messages**.
4. Para receber dados de produção, o app precisa estar **publicado** e a empresa verificada (Etapa 3).

## O que NÃO foi feito

- **Os modelos (templates) não são criados pelo CRM.** Eles são aprovados no WhatsApp Manager com o mesmo nome e idioma que o CRM usa.
- **Sem migração automática da Infobip:** a troca de provedor é pela configuração, com reinício.
- **O painel de saúde e alguns textos de ajuda ainda citam a Infobip.** Eles serão ajustados quando a Meta virar o provedor da produção.

## UX · DX · CX

- 🧑‍💻 **UX:** nada muda para a secretária. A caixa de entrada, os menus, os modelos e os anexos funcionam igual; o provedor é invisível.
- 🛠️ **DX:**
  - Um arquivo novo, `MetaCloud.cs`, no molde do `Infobip.cs`: funções puras para o webhook e o corpo do envio, com 11 testes.
  - O roteamento fica no `ChannelSender`.
  - A regra "pela metade é erro" é a mesma da Infobip.
- 🤝 **CX:**
  - A clínica passa a falar com a Meta sem intermediário: cobrança direta por conversa, sem a mensalidade da Infobip.
  - O risco está na configuração (token, app publicado, modelos aprovados). Por isso a partida recusa configuração incompleta e o envio diz o motivo que a Meta devolveu.
