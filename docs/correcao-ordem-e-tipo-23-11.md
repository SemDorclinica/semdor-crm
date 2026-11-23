# Correção de 23/11/2026: a ordem da lista e o "tipo que o CRM ainda não mostra"

Depois da troca real para o número oficial em coexistência (23/11, produção), o dono viu duas coisas.

## 1. A lista embaralhada

**O que aconteceu.** 319 conversas que já existiam ficaram com `UpdatedAt` = 23/11 13:08. A caixa do CRM e a aba
WhatsApp da Recepção ordenam por `UpdatedAt`, então "há 6 dias" apareceu acima de "há 12 dias". Os dados de produção
já foram corrigidos pela coordenação (UpdatedAt = hora da última mensagem).

**A causa no código.** `Store.Save` (Store.cs) põe `UpdatedAt = agora` em toda gravação. A importação do histórico já
gravava sem mexer na ordem (`SalvarSemMexerNaOrdem`), mas a **troca de número** (`MigrarRemetente`, ligada por
`META_WA_REMETENTE_ANTERIOR` na partida) gravava cada conversa do número anterior pelo `Save` — todas de uma vez, na
hora da partida. O mesmo valia para a **junção** de conversas, a **edição/apagar** e o **telefone que chega depois do
BSUID**.

**A correção.** Uma gravação só para quem NÃO traz mensagem nova: `Store.SalvarPreservandoOrdem` (mantém o
`UpdatedAt`, sobe a `Version`). Usada na importação, na troca de número, na junção (fica com o `UpdatedAt` mais recente
das duas), na edição/apagar e no vínculo telefone↔BSUID. O **eco** do celular continua no `Save`: é mensagem nova, e a
conversa sobe como deve. `LastIncoming` (janela de 24 h) não é tocado por nenhum desses caminhos.

Testes: `OrdemDaListaETipoTests` — importar histórico numa conversa existente deixa `UpdatedAt` e a ordem iguais;
trocar de número (com e sem junção) não reordena; editar/apagar não reordena; o eco sobe.

## 2. "Mensagem de um tipo que o CRM ainda não mostra"

**De onde vem.** É a frase do `MetaWebhooks.Mensagem` para todo `type` fora do `switch` (texto, botão, interativo,
mídia, figurinha, reação, localização, contatos). O código não guarda o tipo original, então **não dá para saber pelo
código qual tipo chegou às 13:22**. Os candidatos documentados pela Meta que caíam ali:

| Tipo da Meta | O que é | Agora |
|---|---|---|
| `unsupported` | conteúdo que a API não entrega (enquete, visualização única…), com `errors[].code` | frase própria; tipo e código no log |
| `request_welcome` | o paciente abriu a conversa pela 1ª vez | descartado (não é conteúdo); tipo no log |
| `system` | aviso de sistema (trocou de número etc.) | descartado; tipo no log (sem o texto, que tem telefone) |
| `ephemeral` | ligou/desligou mensagens temporárias | descartado; tipo no log |
| `interactive` com `nfm_reply` | resposta a formulário (WhatsApp Flows) | frase própria |
| qualquer outro | tipo novo | a frase passa a dizer o tipo: "…não mostra (poll)…"; tipo no log |

O log (`WhatsApp: tipo de mensagem não mostrado na conversa: {Tipo}`) leva **só o nome do tipo** (letras, números e
`_`, até 30) — nunca telefone, nome ou texto. Na próxima ocorrência, o log e a própria conversa dizem qual foi.

## UX · DX · CX

- 🧑‍💻 **UX** — a lista volta a ficar na ordem da última mensagem de verdade, também depois de trocar de número ou
  importar histórico; aviso de sistema da Meta não aparece mais como mensagem "que o CRM não mostra" e não acende
  "precisa responder".
- 🛠️ **DX** — uma regra num lugar só: quem não traz mensagem nova grava com `SalvarPreservandoOrdem`; o eco e o
  `Receive` continuam no `Save`. Tipos novos da Meta aparecem no log pelo nome.
- 🤝 **CX** — a recepção confia na ordem da caixa; a próxima troca de número não embaralha a lista.

## O que não foi feito

- Saber o tipo exato da mensagem de 13:22: o código não guardava; daqui em diante o log e a frase o dizem.
- `system` de troca de número do paciente não vira aviso para a recepção (é descartado, com o tipo no log).
