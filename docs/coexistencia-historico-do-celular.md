# Coexistência: importar o histórico e os contatos do celular (nov/2026, frente C)

**Decisão do dono:** importar o histórico do app do celular (até 180 dias; mídia só dos últimos 14),
uma vez só, nas 24 h depois do Cadastro incorporado. **Correção do dono (23/11):** um número só, o
oficial, para pacientes **e** equipe — o histórico de quem é da equipe não vira conversa de paciente.

## O que a Meta manda

Fonte: https://developers.facebook.com/docs/whatsapp/cloud-api/webhooks/reference/history e
https://developers.facebook.com/docs/whatsapp/cloud-api/webhooks/reference/smb_app_state_sync

- **`history`**: `value.history[]` em blocos (`metadata.phase` 0/1/2, `chunk_order`, `progress`), cada um com
  `threads[]` (`id`, `context.wa_id`, `context.user_id` = BSUID) e `messages[]`. A mensagem **da clínica** é a que
  tem `from` igual ao número da clínica (e não tem `from_user_id`); a do paciente tem `from` dele (ou nenhum) e
  `from_user_id`. Mídia vem como `media_placeholder`, sem id; **a dos últimos 14 dias** chega num webhook à parte
  (`value.messages[]`, campo ainda `history`) com o id. Recusa do compartilhamento: `history[].errors[]` com
  código **2593109**, sem `entry/changes`. Um bloco pode trazer milhares de mensagens: a Meta pede guardar e
  processar depois.
- **`smb_app_state_sync`**: `value.state_sync[]` com `type: contact`, `contact.full_name/first_name/phone_number/user_id`
  e `action: add|remove`.

## O que o CRM faz (atrás de `CRM_IMPORTAR_HISTORICO_CELULAR=true`)

| Regra | Onde |
|---|---|
| Só o número oficial (`META_WA_PHONE_NUMBER_ID`); outro número é ignorado inteiro | `HistoryImport.Ler` |
| O webhook guarda o corpo numa **fila no banco** e responde na hora; teto próprio: **8 MB por bloco, 300 blocos** | `Store.GuardarLoteDoHistorico` |
| Um serviço importa um bloco por vez; **antes de cada bloco lê a equipe pela ponte** — sem resposta, o bloco espera | `HistoryImportWorker` |
| Mensagem com a **data original**, `Status = "importada"`, sentido certo (`out` da clínica com `AgentId = "celular"`) e na ordem da data | `Store.ImportarHistorico` |
| **Nada dispara**: sem aviso, sino, PARAR, confirmação, IA, lembrete, roteamento, reabertura ou "precisa responder"; a janela de 24 h (`LastIncoming`) não muda | idem (não passa pelo `Receive`) |
| Conversa nova nasce **encerrada**; conversa que já existia **não sobe** na caixa (UpdatedAt intacto) | `SalvarSemMexerNaOrdem` |
| Repetição da Meta não duplica (tabela `incoming`, a mesma do `Receive` e dos ecos) | idem |
| Conversa com alguém da **equipe** não entra (contada em `DaEquipe`) | idem |
| Contato só troca o **número pelo nome** em conversa que já existe; nunca cria conversa; `remove` é ignorado | idem |
| Mídia: guarda `meta-media:<id>` só dos últimos 14 dias; se chegar antes do bloco, espera e é aplicada depois | idem |
| Mensagem sem telefone (só BSUID) fica de fora e é contada (`SemTelefone`) | `HistoryImport.Ler` |
| Resumo só com contagens (nunca texto, nome ou telefone) | `Store.ResumoDaImportacao` |

## Integração no `Program.cs` (frente A, Raio-X) — tudo ligado (commits ad7250e, 3ce2831 e 5168b36)

1. Registro: `if (HistoryImport.Ligado(builder.Configuration)) builder.Services.AddHostedService<HistoryImportWorker>();`
2. Webhook POST: quando `HistoryImport.Ligado(...)` e `HistoryImport.TemHistorico(raiz)`, chamar
   `store.GuardarLoteDoHistorico(corpo)` e responder 200 (a fila faz o resto). O teto de 1 MB do corpo
   (`Program.cs:579`) precisa aceitar até `HistoryImport.TetoDoCorpo` quando a importação está ligada.
3. Não lidas: a contagem `unread`/`incomingCount` (`Program.cs:259` e `ApiParaOsApps`) deve **ignorar**
   `m.Status == HistoryImport.StatusImportada` — senão a conversa importada aparece com "não lidas".
4. Selo na tela "importada do celular" para `Status == "importada"`.

## Progresso para a gestão (item 6)

**Configurações → Canais** (onde já ficam o WhatsApp, a conexão com a clínica e as tarifas — uma porta por
pergunta) mostra, só para supervisor e administrador, o quadro **Histórico do celular**:

- a **fase da Meta** (1 de 3: o último dia; 2 de 3: até 90 dias; 3 de 3: de 90 a 180 dias) e o **percentual** dela;
- os **blocos** importados e os que esperam na fila;
- as **mensagens importadas de um total recebido** (total = importadas + puladas);
- as **puladas**: repetidas, da equipe e **só com BSUID** (sem telefone);
- os **erros** (bloco ilegível ou recusado pela fila) e a última frase de erro;
- o **prazo das 24 h**, contado do fim do Cadastro incorporado (`NumeroOficial.ConcluidoEm`), e quando o histórico foi pedido.

Rota: `GET /api/historico-celular` (`HistoryImport.Mapear`, uma linha no `Program.cs`), só gestão
(`WorkspaceStore.RequireManager`); a resposta tem só contagens e datas. A tela (`wwwroot/historico-celular.js`)
relê a cada 20 s enquanto a aba está aberta, usa a grade comum `.metrics` (responsiva em 1366 px e no celular) e
some inteira com a importação desligada ou para quem não é da gestão.

## Fora do resumo do dia e das métricas (item 10)

A mensagem marcada "importada" (`ServiceMetrics.Importada`) não entra nos ciclos de atendimento (tempo de
resposta, conversas iniciadas e encerradas, fila de espera) nem no resumo do dia (mensagens recebidas e
enviadas). A conversa que só tem histórico importado não gera ciclo nenhum. O consumo do mês já não a
contava (só status aceito/entregue/lido).

## UX · DX · CX

- 🧑‍💻 **UX** — a secretária abre a conversa de um paciente e vê o que já foi falado no celular, com a data
  certa, sem que nada antigo apareça como "precisa responder", sino ou mensagem nova. A conversa com médico não
  entra na caixa dela.
- 🛠️ **DX** — duas peças novas (`HistoryImport.cs` e a parcial `Store.HistoryImport.cs`), separadas do `Receive` de
  propósito: nenhum fluxo de paciente roda sobre mensagem antiga. 11 testes com payloads fictícios no formato da doc.
- 🤝 **CX** — a Meta manda o histórico **uma vez só**: a fila no banco sobrevive a reinício, e o bloco só é
  importado com o filtro da equipe. Sem a variável, nada muda.

## O que NÃO foi feito (e por quê)

- **BSUID sem telefone**: as mensagens do histórico sem telefone são contadas e ficam de fora. A frente A
  já abre conversa pelo BSUID no tempo real; levar isso à importação fica para depois.
- **Teste HTTP da rota da gestão**: a guarda é a mesma do Cadastro incorporado (`RequireManager`); o teste por HTTP
  ficou de fora porque o fixture de produção dos testes usa variáveis da Infobip, que este mesmo PR remove.
