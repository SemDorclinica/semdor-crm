# Roteiro do dia da troca: o CRM passa a falar pelo número oficial (coexistência)

Para o dono e para quem cuida do servidor. Decisão do dono (23/11/2026): **um número só**. O número
oficial da clínica atende **pacientes e equipe (médicos)**, continua no WhatsApp Business do celular e passa
a funcionar também no CRM. O número atual do CRM é **aposentado**.

As regras da Meta, com a URL de cada uma, estão em
`OpenBot/Shared/Clinica/whatsapp/coexistencia-regras-meta.md`. O código está em `EmbeddedSignup.cs`
(página `/coexistencia`), `TemplateMigration.cs` (modelos) e no PR da migração (eco, histórico, troca do
remetente). Nada aqui muda produção sozinho: cada passo é de uma pessoa.

## Antes do dia (uma semana antes)

1. **Mesmo portfólio.** No Meta Business Suite, confira que o celular da clínica (o WhatsApp Business do número
   oficial) e a conta do WhatsApp atual do CRM estão no **mesmo portfólio empresarial**. Sem isso, os modelos
   aprovados não migram (a Meta só migra entre contas do mesmo portfólio). Se estiverem em portfólios
   diferentes, **pare aqui** e resolva com a Meta antes.
2. **App atualizado.** WhatsApp Business **2.24.17 ou mais novo** no celular da clínica.
3. **Webhook.** No painel do app da Meta, em WhatsApp › Configuração › Webhook, assine também
   `smb_message_echoes`, `history`, `smb_app_state_sync` e `account_update`, além de `messages`.
4. **Cadastro incorporado.** No painel do app, crie a configuração do Cadastro incorporado (v4 ou v5) e anote
   o **ID do app** e o **ID da configuração**. No servidor, em `/etc/semdor-crm/production.env`:
   `META_ES_APP_ID=<id do app>` e `META_ES_CONFIG_ID=<id da configuração>`. Reinicie o CRM. Sem essas duas,
   nada muda.
5. **Domínio liberado.** No painel do app, em Login do Facebook para Empresas, inclua o endereço do CRM entre os
   domínios permitidos do SDK (a janela da Meta abre a partir de `/coexistencia`).
6. **Forma de pagamento.** Prepare o cartão ou a linha de crédito: a conta do número oficial vai nascer
   **separada** da atual (a Meta converte a conta do próprio app) e precisa de forma de pagamento própria
   para mandar mensagens pagas (lembretes e modelos).
7. **Avisar a recepção** (texto pronto no fim deste roteiro).

## Ensaio com o chip reserva (antes do dia, obrigatório)

O mesmo caminho do dia, com um chip que não é o oficial. É o único jeito de descobrir problema sem
risco ao número da clínica.

1. Celular reserva com WhatsApp Business no chip reserva; mande e receba algumas mensagens fictícias, para
   haver histórico.
2. Num CRM de **teste** (nunca o de produção), com as variáveis do item 4 acima, abra `/coexistencia` como
   administrador e faça o cadastro com o chip reserva.
3. Confira na página: "Coexistência: confirmada (app e CRM)".
4. Clique em **Pedir contatos e histórico à Meta** e confira que as conversas antigas aparecem marcadas
   "importada do celular", sem aviso no sino.
5. Responda pelo celular reserva e veja a resposta aparecer no CRM como "pelo celular".
6. Em **Modelos de mensagem**, clique em **Ver o que migra** (só simula). Confira a lista.
7. **Teste o "Gerar link" hospedado** da Meta também com o chip reserva: se ele oferecer "conectar o app
   WhatsApp Business existente", ele serve; se não, use a página `/coexistencia` no dia.
8. Desligue a coexistência do chip reserva (seção "Voltar atrás") e anote quanto tempo tudo levou.

## No dia (horário sem atendimento; cerca de 1 hora)

| # | Quem | O quê | Onde ver que deu certo |
|---|---|---|---|
| 1 | servidor | Cópia do banco do CRM (`crm.db`) e do diretório de chaves | arquivo com a hora de hoje |
| 2 | dono | Abre `https://<endereço do CRM>/coexistencia` logado como administrador, com o celular da clínica na mão | botão "Conectar o WhatsApp Business do celular" ativo |
| 3 | dono | Na janela da Meta: escolhe **conectar o app WhatsApp Business existente**, digita o número oficial, recebe a mensagem no celular, toca **Conectar** e **Conectar à Plataforma Business**, aceita compartilhar o histórico, cola o código e termina | a página mostra "Número oficial conectado" e "Coexistência: confirmada" |
| 4 | servidor | Dar ao usuário do sistema (o do `META_WA_TOKEN`) acesso à conta nova, no Business Suite › Usuários do sistema › Atribuir ativos | o token atual lista os modelos da conta nova |
| 5 | servidor | Trocar no `production.env` as três variáveis que a página mostra: `META_WA_PHONE_NUMBER_ID`, `META_WA_SENDER`, `META_WA_WABA_ID`; se houver, `CRM_CLINICAL_SENDER` também | página e `production.env` com os mesmos valores |
| 6 | servidor | Rodar o comando de migração do remetente do PR (junta as conversas do número atual no oficial), depois reiniciar o CRM | `/health/ready` ok; conversas antigas abertas no CRM, uma por paciente |
| 7 | dono | Logo em seguida (a Meta dá **24 horas** e só uma vez): **Pedir contatos e histórico à Meta** | data do pedido na página; conversas antigas chegando ao CRM aos poucos |
| 8 | dono | **Ver o que migra** e depois **Migrar os modelos** | tabela: cada modelo "migrado"; os "falhou" e "não migra" dizem por quê |
| 9 | dono | No Gerenciador do WhatsApp, forma de pagamento na conta nova | conta sem aviso de pagamento |
| 10 | dono | Teste real: mandar do celular pessoal ao número oficial, responder pelo CRM e depois pelo celular | as duas respostas no CRM e no celular |
| 11 | dono | Um médico manda uma pergunta ao número oficial | a resposta do sistema chega a ele, e a conversa **não** aparece na caixa de entrada de pacientes |

> ⚠️ **Ordem (corrigida em 23/11/2026):** a importação do histórico só aceita webhooks cujo `phone_number_id` é o `META_WA_PHONE_NUMBER_ID` configurado (`HistoryImport.cs:114`). Por isso o número oficial precisa estar nas variáveis (passos 4 a 6) **antes** de pedir contatos e histórico (passo 7) — pedido antes da troca, o histórico chega e é descartado, e a Meta só o envia uma vez. Os passos 4 a 7 cabem com folga nas 24 h. `CRM_IMPORTAR_HISTORICO_CELULAR=true` já precisa estar no `production.env`; no passo 5, inclua também `META_WA_REMETENTE_ANTERIOR` (número atual, só dígitos) para a migração do passo 6.

### Aposentar o número atual

- Depois do passo 10, o número atual **para de ser usado pelo CRM**. Quem escrever a ele **não recebe resposta**
  (o dono decidiu não ter resposta automática "mudamos").
- Avise os pacientes e a equipe pelo número oficial, numa mensagem escrita pela clínica, e atualize o número no
  site, no Google e nas assinaturas.
- No Gerenciador do WhatsApp, o número atual pode ficar parado algumas semanas (para conferir se ainda chega
  mensagem) e depois ser **removido** da conta. Remover é decisão do dono, depois de conferido.
- Os médicos que guardaram o número atual precisam salvar o oficial.

### O que a recepção passa a ver no celular

- **As perguntas dos médicos e as respostas do sistema** passam a aparecer **também no celular da recepção**,
  porque é o mesmo número. É dado de agenda e de paciente visível a quem pega o aparelho: o celular fica com
  senha e com quem atende.
- **Os lembretes das 06:00** saem pelo número oficial e aparecem no celular de manhã.
- O que o celular responde aparece no CRM como "pelo celular", e a conversa sai de "precisa responder".
- **Saem do app do celular** (regra da Meta para coexistência): etiquetas, respostas rápidas, saudação e
  ausência, listas de transmissão (ficam só leitura), catálogo, mensagens temporárias e de visualização única.
  Grupos e chamadas continuam no celular, mas não vão para o CRM.
- O celular **não pode ficar sem abrir o WhatsApp por cerca de 14 dias**: a Meta desconecta o número do CRM.

## Voltar atrás

**Antes do passo 8** (as variáveis ainda são as do número atual): basta desligar a coexistência no celular da
clínica: WhatsApp Business › **Configurações › Conta › Plataforma Business › Desconectar conta**. O CRM continua no
número atual como hoje. O CRM recebe o aviso da Meta (`PARTNER_REMOVED`).

**Depois do passo 8:**
1. No servidor, volte o `production.env` às variáveis antigas e restaure a cópia do banco do passo 1 (a migração do
   remetente mexeu nas conversas). Reinicie o CRM.
2. No celular, desconecte como acima. O número oficial volta a ser só do app.
3. O que o CRM gravou entre a troca e a volta fica na cópia do banco de antes da restauração: guarde-a.

O que a documentação da Meta **não** diz (marcado na pesquisa): o que acontece com a conta convertida e com os
modelos migrados depois de desconectar, e se há limite de vezes para refazer o cadastro. Reconectar é refazer o
cadastro, e o histórico só sincroniza de novo assim.

## Texto para avisar a recepção (sugestão; revise antes)

> A partir de <data>, o WhatsApp da clínica no CRM passa a ser o número oficial, o mesmo do celular da recepção.
> O que vocês responderem pelo celular aparece no CRM, e o que responderem pelo CRM aparece no celular: combinem
> quem responde o quê para ninguém responder duas vezes. Etiquetas, respostas rápidas e mensagens de ausência
> saem do app do celular; use as do CRM. As perguntas dos médicos ao sistema também vão aparecer no celular.
> Abram o WhatsApp do celular todos os dias.

## UX · DX · CX

- 🧑‍💻 **UX.** No dia, o dono usa uma página só, com a ordem dos botões igual à ordem do roteiro e com o prazo de
  24 horas escrito. A recepção continua no CRM, agora vendo também o que sai pelo celular. O custo é ver no
  celular as mensagens da equipe e do lembrete.
- 🛠️ **DX.** A página e as rotas ficam num arquivo (`EmbeddedSignup.cs`) e os modelos noutro
  (`TemplateMigration.cs`); no `Program.cs` é uma linha. Tudo desligado sem `META_ES_APP_ID` e
  `META_ES_CONFIG_ID`. Os testes usam uma Graph falsa. O token do cadastro fica cifrado com as chaves do CRM em
  `numero-oficial.json`; a operação do dia a dia continua com o token do usuário do sistema.
- 🤝 **CX.** A clínica passa a atender pelo número que os pacientes já conhecem, sem perder os modelos aprovados
  (desde que estejam no mesmo portfólio). Custos: o que sai pelo app continua grátis; o que sai pelo CRM paga o
  preço da Meta, na conta nova. O principal risco é o portfólio; o segundo é a recepção responder em dobro.

## O que não foi feito, e por quê

- **Não testado com a Meta de verdade**: os testes usam uma Graph falsa. O ensaio com o chip reserva é o que
  prova o caminho.
- **O "Gerar link" hospedado não foi testado**: a documentação não diz se ele aceita coexistência; por isso a
  página própria existe e o ensaio inclui os dois.
- **PIN de duas etapas**: a coexistência não usa o `/register`, e a documentação não diz nada sobre PIN nesse
  caso. Se a Meta pedir, ele é definido no Gerenciador do WhatsApp.
- **Os campos do webhook não são assinados pelo código**: a assinatura `subscribed_apps` liga o app à conta, mas
  quais campos chegam se escolhe no painel do app (passo 3 de "Antes do dia").
- **O token do cadastro não é usado pelo CRM no dia a dia**: o recomendado é dar ao usuário do sistema acesso à
  conta nova (passo 7). O token cifrado fica de reserva e não é exibido em lugar nenhum.
