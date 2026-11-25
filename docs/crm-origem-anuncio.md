# Conversas que vêm do anúncio da Meta (25/11/2026)

O dono pediu para marcar no CRM as conversas que vêm do **anúncio da Meta** (Click-to-WhatsApp). Exemplo: a campanha "C1 História | WhatsApp direto | Macaé", com o texto pronto "Quero agendar uma avaliação".

Não é ferramenta de campanha (veja `CLAUDE.md`). Serve para saber **de onde o paciente veio** e **se alguém o atendeu**.

## Como funciona

1. **O que a Meta manda.** A primeira mensagem de quem toca no botão do anúncio traz o objeto `messages[].referral` da Cloud API, com estes campos:
   - `source_url`;
   - `source_id`: o id do anúncio ou da publicação;
   - `source_type`: `ad` ou `post`;
   - `headline` e `body`;
   - `media_type`;
   - `ctwa_clid`: o id do clique.

   O CRM descartava esse objeto. Agora o `MetaWebhooks` o lê (`OrigemDoAnuncio.Ler`), só na mensagem do paciente: o eco da clínica não tem `referral`.

2. **A origem fica na conversa.** O campo `Conversation.Anuncio` é gravado **uma vez**, na primeira mensagem com `referral`, e nunca é sobrescrito. A trilha registra "Origem: anúncio da Meta «título» (id …)".

3. **A etiqueta "Anúncio"** (id `anuncio`):
   - é criada no cadastro de etiquetas se faltar, como as de setor;
   - entra na conversa sem tirar as etiquetas da equipe (respeita o limite de 10);
   - aparece na lista e no cabeçalho, como qualquer etiqueta;
   - a equipe pode tirá-la; a origem continua gravada.

4. **Dados do contato → Origem do contato** mostra "Anúncio da Meta · «título» · data e hora".

5. **O contador fica em Relatórios** (uma porta só, sem tela nova). O bloco "Conversas vindas de anúncio" mostra, por dia e por anúncio, dentro do período do relatório:
   - quantas conversas vieram;
   - quantas tiveram **resposta de gente** (equipe ou celular da clínica; a automação não conta);
   - quantas foram concluídas como **"Agendamento realizado"**.

   O cálculo é do servidor (`Store.ResumoDosAnuncios`, `GET /api/ads/summary`), e a rota é só da gestão.

6. **O que veio antes deste código.** Na partida, as conversas cuja primeira mensagem, a partir de 24/11/2026, é o texto pronto "Quero agendar uma avaliação" são marcadas como anúncio **retroativo**:
   - a Meta não mandou o id do anúncio para elas, então o relatório mostra "anúncio não identificado (pelo texto pronto)";
   - cada marcação fica na trilha;
   - a marcação é idempotente (`MarcarAnunciosRetroativos`);
   - não mexe na `Version`, então a caixa de entrada não embaralha;
   - roda depois do backup da publicação.

## 🧑‍💻 UX

- A secretária vê a etiqueta "Anúncio" na lista e sabe que é alguém que chegou pelo anúncio, sem perguntar.
- A gestão vê, em Relatórios, quantos vieram de cada anúncio, quantos foram atendidos e quantos agendaram.

## 🛠️ DX

- Peças novas:
  - um arquivo, `OrigemDoAnuncio.cs` (modelo, leitura, marcação, retroativo e contador);
  - um campo em `Incoming` e em `Conversation`;
  - uma rota;
  - um bloco em Relatórios.
- A criação de etiqueta automática virou `Store.GarantirEtiqueta`, a mesma para o setor e para o anúncio.
- Testes em `OrigemDoAnuncioTests`, só com dados fictícios. Eles cobrem:
  - origem e etiqueta uma vez só;
  - mensagem sem referral;
  - o contador;
  - o retroativo idempotente.
- **Contrato com os apps:** não mudou. A etiqueta chega à aba WhatsApp do Clinica pelo `Labels` que já existe (`AppConversation.Labels` e `GET /api/labels`).

## 🤝 CX

- A clínica passa a medir o anúncio pelo que interessa: paciente atendido e agendado.
- Custo zero: o dado já vinha da Meta e era descartado.
- Risco baixo:
  - campo novo e opcional;
  - o retroativo só toca conversas que começaram com o texto pronto desde 24/11;
  - tem trilha e backup antes.

## O que não foi feito

- **Contrato `ApiParaOsApps`/`ContratosDoCrm`:** sem campo novo. A aba do Clinica já mostra a etiqueta. O título do anúncio fica só no CRM web; se o Clinica precisar dele, o campo entra no fim do record, com valor padrão.
- **Episódio novo:** um segundo anúncio na mesma conversa não troca a origem. Fica a primeira, como pedido.
- **"Agendou" por consulta marcada pela ponte:** conta-se a conclusão "Agendamento realizado". Ligar o agendamento real da ponte à conversa é outro passo.
- **Custo por conversa e conversões da Meta (`ctwa_clid` → Conversions API):** fora do escopo. O `ctwa_clid` fica gravado para isso.
