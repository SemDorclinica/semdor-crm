# O chat da equipe da clínica no CRM (out/2026)

A secretária passa o dia no CRM e o médico, nos apps da clínica. Até aqui, o recado do médico
("remarca a Maria das 10h", "a agenda de amanhã está cheia?") chegava num app que ela não estava
olhando. Agora o **mesmo chat dos apps** abre no CRM, num painel **Equipe** por cima de qualquer tela:

- os canais (`# Geral`, `# Recepção`) e as conversas diretas com quem atende;
- a conversa com o **Sistema SemDor**, que responde à agenda do dia com quem confirmou, quem pediu
  para remarcar e quem já chegou. São regras sobre os dados da agenda, sem IA e sem nada saindo da
  clínica (mapa no repositório Clinica: `docs/sistema-semdor-e-pedidos-a-recepcao.md`);
- os **pedidos à recepção** como cartão, com **Deixa comigo**, **Concluir** e **Não foi possível**. O
  desfecho volta sozinho para quem pediu, no chat dele.

Os pedidos abertos também entram no **sino** (regra 4: o que pede ação vira aviso) e no **Meu dia**.
Vêm **primeiro**, porque alguém da equipe está esperando.

## Como funciona

- Nada do chat mora no CRM. As conversas e os pedidos são do banco da clínica. O CRM chama a ponte
  (`/crm/v1/team/*`) **em nome do login da sessão** (o mesmo login do sistema, `CRM_CLINIC_LOGIN`), e a
  ponte confere de novo que a pessoa pode entrar no CRM antes de agir em nome dela. Quem vê o quê é a
  regra do chat dos apps (`ChatEquipeRegras`). A tela não escolhe em nome de quem fala.
- Rotas do CRM, com sessão e CSRF:
  - `GET /api/team/panel`
  - `POST /api/team/open`, `update`, `send`, `pulse`, `signal`, `search`
  - `GET /api/team/text/{id}`
  - `GET /api/team/requests`
  - `POST /api/team/requests/{id}`, com a ação `take`, `done` ou `not-done`
- A chave da conversa é conferida no CRM (`canal:…`, `direta:a:b`, `sistema:id`) antes de ir à ponte.
- A recusa da ponte chega com a frase dela: 403 "esta conversa não é sua", 409 "pedido já
  encerrado", 503 "chat ainda não liberado nesta instalação".
- Relógio da tela (`team-chat.js`):
  - pulso a cada 10 s, que acende o número do botão Equipe, o aviso na tela, o som e, com a aba em
    segundo plano, o aviso do navegador;
  - com o painel aberto, a conversa é relida a cada 4 s, só o que mudou;
  - a lista é relida a cada 30 s ou quando o pulso acha algo;
  - os pedidos para o sino ficam guardados por 10 s por pessoa.
- **Conversa do paciente** (no cartão do pedido e nas linhas da agenda): abre a conversa em que a
  recepção já conferiu a ficha daquele paciente. Sem ela, leva à Agenda com o nome na busca, onde
  "Enviar mensagem" começa a conversa (regra 5: o telefone não é identidade).
- **Demonstração** (`CRM_DEMO`): `DemoTeamChat`, com pessoas e pacientes fictícios em memória, para ver
  a tela sem ponte.

## Como ligar

Precisa das três peças, nesta ordem:

1. **Clinica**: publicar os apps (Recepção, Consultório, Financeiro, Gerente). Na primeira abertura
   eles aplicam a migration `SistemaEPedidosDaEquipe`.
2. **VPS 1**: rodar de novo `deploy/ponte-crm/papel-ponte-crm.sql` como `postgres` (dá à ponte a
   escrita no chat e nos pedidos) e publicar a ponte nova.
3. **VPS 2**: `CRM_TEAM_CHAT_ENABLED=true` no `/etc/semdor-crm/production.env` e publicar este CRM.

Sem a variável, nada muda: o botão Equipe não aparece e as rotas respondem 404. Com a variável e a
ponte antiga, o painel diz "Atualize a ponte do Clinica para usar o chat da equipe".

## Comparação dos caminhos

| | Painel "Equipe" sobre qualquer tela (escolhido) | Página nova "Equipe" no menu | Só os pedidos no sino, sem chat |
|---|---|---|---|
| 🧑‍💻 UX | Lê e responde ao médico sem sair da conversa com o paciente; o número no topo avisa | Troca de tela e perde o que estava fazendo | Não responde ao médico; a conversa continua no app |
| 🛠️ DX | Um módulo (`team-chat.js`) e um CSS, montados como os outros | Mais uma página no roteador e no menu | Menos código, mas metade do pedido da direção |
| 🤝 CX | Parece um produto só (o chat é o mesmo dos apps) | Bom, mas mais cliques | Recado do médico continua fora do lugar onde a secretária trabalha |

A regra "uma porta por pergunta" foi respeitada. O painel é a única porta do chat no CRM, e o sino
leva ao cartão do pedido dentro dele.

## 🧑‍💻 UX

- O botão **Equipe** (ao lado do sino) mostra as não lidas. Mensagem direta, menção e pedido tocam um
  aviso curto, e o som desliga no próprio painel.
- O cartão é o mesmo do app: números do dia, selos com as palavras do balcão e perguntas prontas numa
  fileira acima do campo. Enter envia e Shift+Enter quebra a linha.
- Concluir pede o que foi feito (vai para quem pediu). "Não foi possível" exige o motivo. Enquanto o
  campo do desfecho está aberto, a releitura não apaga o que a pessoa escreve.
- Responsivo: no notebook (1366) a lista e a conversa ficam lado a lado. No celular (≤ 760) o painel
  ocupa a tela, a lista vira uma fileira que rola para o lado e a linha do cartão quebra (nome inteiro
  em cima, selo e botão embaixo). Conferido em 1366 × 768 e 375 × 812.

## 🛠️ DX

- Peças:
  - `TeamChat.cs`: `ITeamChat`, `BridgeTeamChat` e `TeamRequestNotices`;
  - `TeamChatDemo.cs`;
  - `IClinicConnector.TeamCall`;
  - `wwwroot/team-chat.js` e `team-chat.css`;
  - o `kind` `team-request` em `reception.js`.
- `ReceptionNotice` ganhou campos opcionais no fim (`Detail`, `RequestId`, `State`, `Owner`). Os
  avisos antigos não mudam.
- Contrato com o Clinica: records `TeamChat*` e `TeamRequest*` no fim de `ClinicContracts.cs`, que
  continua **idêntico** nos dois repositórios.
- Testes:
  - `TeamChatHttpTests`: desligado sem a variável, fala em nome da sessão, chave estranha não chega à
    ponte, frase da recusa, pedido primeiro no sino, só vira aviso o pedido aberto que a pessoa trata;
  - `tests/team-chat.test.cjs`: mescla da releitura, escape do cartão, ações por situação, motivo
    obrigatório, tom desconhecido vira neutro.
- Nenhuma tabela nova no SQLite do CRM (`DeploymentCheck` intacto) e nada de `ai-config`.

## 🤝 CX

- O recado do médico chega onde a secretária trabalha, com dono e resposta. É o que "parece
  profissional".
- Custo: nenhum serviço novo. Por aba aberta, uma chamada à ponte a cada 10 s (pulso) e, com o painel
  aberto, uma a cada 4 s.
- Risco: desligado por padrão. A ponte fora do ar não derruba o sino; ficam os avisos da agenda.

## O que NÃO foi feito, e por quê

- **Anexar arquivo, paciente ou documento pelo CRM e corrigir mensagem**: ficam nos apps, onde abrir a
  ficha e o documento registra o acesso ao prontuário. O CRM mostra que há um anexo.
- **Remarcar a partir do cartão do pedido**: remarcar é na conversa do paciente (ficha conferida) ou na
  agenda, com o fluxo idempotente de sempre (`ClinicScheduling`). O cartão leva até lá.
- **Busca nas mensagens da equipe na tela**: a rota existe (`/api/team/search`), mas a tela ainda não
  tem a lupa. Fica para a próxima rodada, se a recepção pedir.
