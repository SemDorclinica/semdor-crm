# Status real do envio e "Resolvido / Não resolvido" (dez/2026)

Pedido do dono. Este documento cobre a parte do servidor; a tela (tiques, aba e botão) é do Design SemDor, com o contrato abaixo.

## 1. O status real do envio

**O problema.** Quando a resposta HTTP da Meta não chegava (5xx, tempo esgotado), a mensagem ficava `uncertain` para sempre
e a atendente via "Resposta inconclusiva da Meta". De 24/11 a 1/12 foram 4 casos em ~1.341 envios. Nos casos olhados
(conversa `f45516f7…`, 12h02 e 12h08), nenhum webhook chegou depois: a mensagem não tinha saído, e a Flavia reenviou à mão.

**Agora** (`ConfirmacaoDoEnvio.cs`):
1. Todo envio leva o nosso id em `biz_opaque_callback_data` (texto, mídia e modelo saem pelo mesmo `MetaWebhooks.Corpo`).
2. O webhook de status casa pelo nosso id e, sem ele, pelo wamid guardado. O wamid é gravado quando chega.
   O "sent" da Meta passa a valer: vira ✓ (`accepted`).
3. Sem confirmação, a mensagem fica `uncertain`, que a tela desenha como relógio, sem a frase de erro. Uma conferência no
   banco (`workspace`, kind `send-check`) acompanha:
   - **~2 min sem webhook:** reenvio UMA vez, com o MESMO id interno. O recibo de qualquer das duas tentativas cai na
     mesma mensagem.
   - **~2 min depois do reenvio, ainda sem confirmação:** `failed` com "A Meta não confirmou o envio, nem depois de uma
     nova tentativa automática. Use Reenviar." Só aí aparecem o aviso e o "Reenviar".
   - **Webhook que chega depois prevalece:** tira a mensagem dessa falha declarada pelo CRM. Não desfaz um `failed` que a
     própria Meta mandou.
4. **O que não se reenvia sozinho:** o envio interrompido por reinício do servidor (pode ter saído) e o SMS. Esses viram
   `failed` depois de 30 min sem relatório.
5. **Só a falha de verdade pede ação:** `deliveryAttention` e "Tentar de novo" olham só `failed`.

⚠️ **Limite honesto.** A Meta não aceita chave de idempotência. Se ela recebeu o primeiro envio e TODOS os webhooks dele
atrasarem mais de 2 min, o paciente recebe duas vezes. O CRM garante que só há UM reenvio, nunca concorrente, e nunca
depois de um webhook.

## 2. Resolvido / Não resolvido

**O problema.** A Flavia usava a nota interna como marcação (~119 "resolvido", ~74 "janela fechada", ~9 "agendado" desde
24/11). Das conversas com essas notas, a maioria seguia aberta, e ninguém sabia quem já tinha sido atendido.

**Agora** (`SituacaoDaConversa.cs`):
- **Campos:** `ResolvedAt`, `ResolvedBy`, `ResolvedReason` (null ou `scheduled` = Agendado).
- **`inboxState`, na lista e no GET da conversa:**

  | Valor | Quando |
  |---|---|
  | `resolved` | foi marcada |
  | `window-closed` | WhatsApp, sem resolução, última mensagem do paciente há ≥ 24 h (calculado: abre e fecha sozinho) |
  | `attend` | todos os outros casos |

- **`POST /api/conversations/{id}/resolved` `{ version, resolved, reason }`:**
  - Qualquer um com acesso à conversa pode marcar. É idempotente, e o 409 sai pela versão da equipe.
  - `resolved:true` também CONCLUI a conversa, com o resultado "Solicitação resolvida" ou "Agendamento realizado".
  - `resolved:false` reabre a conversa.
- **O paciente escreveu de novo:** a conversa volta sozinha para "A atender", com uma linha na auditoria.
- **Notas internas:** continuam, para texto livre.

**Migração única** (na partida, marcada em `workspace` `migration/situacao-das-notas`, com a contagem e uma linha no log):
- Só conta a nota mais recente de cada conversa, e só se o paciente não escreveu depois dela.
- "resolvido" vira `resolved`; "agendado" vira `resolved` com o motivo `scheduled`. "não resolvido" não conta.
- "janela fechada" não é gravada, porque o estado já é calculado.
- Nada é apagado e as conversas antigas não são concluídas: só ganham a situação.
- Simulação no banco de produção (1/12, leitura): 77 resolvidas e 6 agendadas (55 delas abertas). Ficam a atender
  23 conversas em que o paciente escreveu depois da nota e 11 cuja nota mais recente é texto livre.

## O que NÃO foi feito, e por quê
- **A tela** é do Design SemDor (`crm/situacao-e-tiques`), com o contrato acima.
- **Os apps (Recepção):** a API dos apps (`ApiParaOsApps`) não mudou. A situação ainda não aparece na tela nativa; entra
  com o contrato dos dois repositórios, numa PR própria.
- **Nada no WhatsApp da clínica nem na transcrição de áudio.**

## 🧑‍💻 UX
- Some o erro falso: a mensagem fica no relógio por no máximo ~4 min e, quase sempre, vira ✓ sozinha. O "Reenviar" só
  aparece quando há o que reenviar.
- Um toque marca "Resolvido", a conversa sai de "A atender", e volta sozinha se o paciente escrever. A "janela fechada"
  aparece sem ninguém precisar anotar.

## 🛠️ DX
- Dois arquivos novos, sem tabela nem coluna nova: a conferência e o wamid usam o `workspace`, que o backup já leva.
- As regras são puras e têm teste: `ConfirmacaoDoEnvioTests`, `SituacaoDaConversaTests` e o recibo do "sent" e do wamid
  em `MetaCloudTests`.

## 🤝 CX
- Menos reenvio manual e nenhuma mensagem perdida por causa de um 5xx da Meta.
- A clínica passa a saber quem já foi atendido, sem perder as notas antigas.
