# Redesenho da central (out/2026)

Pedido da direção: um CRM com cara de produto profissional, com estilo, movimento e
microinterações, principalmente nas conversas. A conversa deveria parecer a do WhatsApp, mas com o
estilo próprio da SemDor. A agenda estava feia, o sino precisava de correção e as regras de tela
deviam ser cumpridas de verdade.

## A decisão do visual

A skill de design (Impeccable) apresentou quatro mundos visuais em esboço: "tarja de remédio",
"agenda de balcão", "sinalização de terminal" e o padrão de CRM. A direção recusou os temáticos e
escolheu **o padrão de CRM com acabamento de produto grande**, com a conversa no nível do
**WhatsApp Business/Web**. Também pediu a barra lateral **branca** (sem faixa azul) e a logo colorida
inteira. A decisão está em `PRODUCT.md` (Brand Commitments) e o contrato da superfície em
`.impeccable/surfaces/`.

## O que mudou

| Parte | Antes | Agora |
|---|---|---|
| Camada visual | quatro camadas (`style`, `clinic-ui`, `workspace-ui`, `reception`) brigando com `!important` | **`design.css`**, a última camada, com tokens (cores, raios, sombras, movimento). As anteriores ficam por baixo, para as telas não redesenhadas |
| Conversa | balões retos; hora e situação em texto embaixo | balões com cauda só no primeiro de cada sequência; hora e tiques **dentro** do balão (relógio, ✓, ✓✓, ✓✓ azul quando lida, alerta na falha); selo do dia "Hoje/Ontem" fixo no topo; papel de parede com padrão próprio; barra de digitação em pílula com anexo, áudio e enviar redondo |
| Lista de conversas | etiquetas cortadas, linhas apertadas | avatar com cor estável por pessoa, canal no canto do avatar, nome, hora, prévia e não lidas em uma leitura; separadores finos |
| Agenda | lista por dia com filtros soltos | **semana em abas** (dia, quantidade, alerta de quem pede contato), **filtro por profissional** com cor própria, **linha do tempo** com ponto da cor da situação e o traço **"agora"** no dia de hoje |
| Sino | número = pendências (nunca sumia); avisava de novo ao abrir | **visto/lido** como no Clinica: abrir o sino zera o número; o destaque sai ao clicar ou em "Marcar todas como lidas"; abas "Pedem ação" e "Confirmaram"; Esc fecha; balança quando chega aviso novo; nada de toast ou aviso do sistema com o sino aberto |
| Cor | tudo branco | **cor por módulo** (sem faixa azul): Atendimentos azul, Meu dia âmbar, Agenda verde, Relacionamento violeta, Contatos turquesa, gestão índigo/laranja/rosa — no selo do ícone da barra lateral, no selo do título e numa lavagem suave no topo da tela, sobre um fundo azulado claro |
| Barra lateral | — | clara, com hover suave: o fundo acende, o ícone dá um passo à frente e o item ativo vira um cartão com o selo preenchido |
| Funções que saíram | IA, funil, tarefas e fila de ligações escondidos por CSS | removidos do HTML e do JS (regra 3) |

### Movimento (`motion.js`)

As telas são redesenhadas inteiras a cada atualização. Uma animação só no CSS faria a lista piscar
a cada poucos segundos. Por isso o `motion.js` observa o que mudou e marca só o que é **novo**:

- a mensagem que chega desliza do seu lado;
- o tique que muda dá um pulo curto;
- a conversa nova desce do topo;
- a tela que abre sobe 6 px;
- os dias da agenda entram em cascata.

Com `prefers-reduced-motion`, tudo fica parado. Sem o arquivo, a central funciona igual, só sem movimento.

### Sino com visto/lido (servidor)

- `NoticeMarks` (em `ReceptionNotices.cs`) guarda dois conjuntos por chave do aviso: **visto** (o
  número do sino) e **lido** (o destaque). Têm teto de 500 e guardam só a chave, não a hora.
- As marcas ficam no SQLite (`workspace`, kind `notice-marks`), uma linha por atendente, e valem em
  qualquer computador.
- Rotas novas:
  - `GET /api/notices/state` devolve os avisos e o que já foi visto e lido.
  - `POST /api/notices/seen` e `POST /api/notices/read` recebem `{ ids }`.
- Contra um servidor antigo (`/notices/state` responde 404), a tela volta ao `/api/notices` e conta
  as pendências, como antes.

## UX · DX · CX

- 🧑‍💻 **UX:** a conversa se lê como no celular da secretária. A situação da mensagem está no
  próprio balão, sem frase para ler. Na agenda, ela escolhe o dia e o profissional em um clique e vê
  "agora" no dia de hoje. O sino só mostra número quando há novidade e para de insistir depois de
  aberto. Tudo responde em 1366 px, em monitor largo e no celular, onde a semana rola de lado e os
  cartões viram uma coluna.
- 🛠️ **DX:**
  - Peças novas: `design.css` (a camada visual comum agora é ela; `reception.css` guarda as regras
    de função), `motion.js` e três rotas pequenas.
  - O que decide (número do sino, aba, novidade, cor do avatar) mora em funções puras testadas em
    `tests/design-motion.test.cjs` e `tests/Clinica.Crm.Tests/NoticeMarksTests.cs`.
  - Mudou a marcação: as mensagens têm `data-mid`, `.msg-meta` e o tique; a agenda tem
    `#agendaWeek` e `#agendaPros`; o sino tem `#noticeTabs` e `#noticeReadAll`.
- 🤝 **CX:**
  - Parece produto profissional, com a logo inteira e a cor da marca no lugar certo.
  - Sem custo novo: nenhuma fonte, biblioteca ou serviço externo, e a CSP continua `'self'`.
  - Risco baixo: mudou a camada visual, e as regras de agenda, de aviso e de envio são as mesmas.
    O sino aceita servidor antigo.

## O que não foi feito

- As telas de gestão (visão geral, operação, relatórios, auditoria, configurações) herdaram os
  tokens, mas não foram redesenhadas peça por peça.
- As camadas antigas de CSS não foram apagadas. Removê-las exige revisar tela por tela, e
  fica para uma limpeza à parte.
- Não há fonte própria: a CSP e a regra "sem nada externo" mantêm a fonte do sistema (Segoe UI
  Variable no Windows da recepção).
