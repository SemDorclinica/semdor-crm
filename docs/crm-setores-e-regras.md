# Atendimento por setores: menu, regras e configuração (out/2026)

> ⚠️ **Substituído em dez/2026 por [`crm-caixa-unica.md`](crm-caixa-unica.md).** O menu e o
> reconhecimento da opção (seção "Como o sistema reconhece o setor") continuam valendo. Saíram:
> responsável, cobertura, as regras de assumir, o tempo do setor, o setor padrão e a distribuição
> automática. A opção escolhida agora vira um filtro da lista, e ninguém recebe a conversa sozinho.

Pedido da direção para a entrada em produção. A primeira mensagem do paciente recebe a mesma
mensagem do CRM antigo. A Clínica SemDor foi dividida em duas, para cada setor ter a sua equipe:

| Nº | Opção no WhatsApp | Descrição | Especialidade | Clínica (filtro) |
| --- | --- | --- | --- | --- |
| 1 | Clínica SemDor | Clínica da dor, bloqueio simpático venoso e infiltrações | ClinicaDaDor | Clínica SemDor |
| 2 | SemDor Acupuntura | Acupuntura na Clínica SemDor | Acupuntura | Clínica SemDor |
| 3 | Clínica Mater Yang | Infertilidade e suplementação para gestação | — | Clínica Mater Yang |
| 4 | Outras especialidades | Geriatria, ginecologia, psiquiatria e endocrinologia | — | Outras especialidades |

## A tela: Configurações → Atendimento (uma página, um botão Salvar)

A cliente pediu configuração **enxuta e simples**. Tudo o que decide o atendimento cabe numa página só:

1. **Mensagem de boas-vindas**: liga/desliga o menu e edita o texto. "Ver como o paciente recebe" mostra a prévia.
2. **Setores e responsáveis**: nome no WhatsApp (até 24 letras, para caber na lista), descrição,
   **responsável** e **cobertura** (toque nos nomes). Há um aviso quando o setor não tem responsável ou
   não tem cobertura. **"Usar os 4 setores da SemDor"** preenche a tabela acima e mantém quem já
   respondia pelo mesmo nome ou pela mesma especialidade. Nada vale até clicar em **Salvar**.
3. **Regras**: três escolhas, sem texto para editar (ver abaixo).

As secretárias também veem a página, só para leitura: mostra como as conversas chegam até elas.

As outras abas ficaram assim:
- **Lembretes**: confirmação do dia e mensagem ao marcar, sem mudança de regra.
- **Equipe**: o cartão de cada pessoa mostra os setores dela (responsável em azul, cobertura marcada).
- **Respostas salvas**, **Modelos WhatsApp** e **Recall**: sem mudança.
- **Canais e tarifas**: as tarifas entraram aqui, e os cartões "Instagram/Messenger planejados" saíram.

**Saíram inteiros**:
- O **expediente da recepção**: horário, datas fechadas, mensagem fora do horário, a medição "dentro do
  expediente" dos relatórios, a rota `/api/reception/hours` e os testes dele. A distribuição não olha
  mais horário.
- O editor antigo de menu com submenus (`flow-editor.js`) e o "renomear especialidade".
- As regras por palavra-chave, que já estavam escondidas.

## Como o sistema reconhece o setor

1. **Primeira mensagem** de uma conversa nova (ou reaberta): sai o menu. O texto traz a lista numerada
   com as descrições, como no CRM antigo, e o botão **Ver opções** abre a lista para tocar.
2. **Resposta**: vale o toque na lista, o número ("2", "opção 2") ou o texto da opção. Vale também
   uma frase com palavras do setor: "quero engravidar" vai para Mater Yang, "é pra acupuntura" vai para
   Acupuntura, "infiltração no joelho" vai para a Clínica SemDor (`SectorMatcher`).
3. **Dúvida**: quando a frase aponta para dois setores ("dor ou acupuntura?"), ou para nenhum, o menu
   volta uma vez. Na segunda resposta sem setor, a conversa vai para a recepção, como antes.
4. **Encaminhado**: o paciente recebe *"Certo! Seu atendimento foi encaminhado para **setor**. Em
   instantes nossa equipe continua por aqui."* A mensagem sai também quando a responsável já recebeu a
   conversa. Ela não sai se alguém da equipe já escreveu.

## Regras de assumir

| Situação | Quem fica com a conversa |
| --- | --- |
| Responsável do setor conectada, disponível, sem folga e abaixo do limite | Ela recebe na hora |
| Responsável fora, cobertura disponível | A cobertura com menos conversas abertas |
| Ninguém do setor disponível | A conversa espera no setor. O CRM entrega sozinho quando alguém do setor entrar |
| **Durante o tempo do setor** (padrão 10 min; regra 1) | Só a equipe do setor e a gestão (admin/supervisor) podem clicar em **Assumir** |
| **Depois desse tempo** | Qualquer atendente pode assumir; o paciente não fica sem resposta |
| Setor sem responsável cadastrado, ou regra em "Sem prioridade" | Qualquer atendente assume a qualquer momento |

### As três regras da tela

| Regra | Opções | Padrão | O que faz |
| --- | --- | --- | --- |
| Tempo só da equipe do setor para assumir | Sem prioridade, 5, 10, 15, 30 min, 1 h | 10 min | A tabela acima |
| Paciente que volta depois de concluído | Desligado, até 1, 3, 7, 15 ou 30 dias | 7 dias | O paciente não recebe o menu de novo. Vai ao mesmo setor e a quem o atendeu, se ela estiver disponível. Se não estiver, vai para a equipe do setor. Ele recebe *"Que bom falar com você de novo! Seu atendimento continua com a equipe de **setor**."* |
| Quem pede atendente ou não escolhe vai para | Qualquer atendente ou um setor | Qualquer atendente | Quem escreve "atendente"/HUMANO, ou não consegue escolher no menu, vai para esse setor, pela mesma regra de responsável e cobertura |

Os textos ao paciente são fixos, de propósito: a configuração tem escolhas, não redação. As regras
ficam em `reception-rules/main` (`ReceptionRules`) e são salvas por `POST /api/reception/rules`. O menu é
salvo por `POST /api/reception/menu`, que não mexe nos lembretes.

A atendente fora do setor que tenta assumir cedo vê o motivo e o horário em que a conversa fica livre:
*"Este paciente escolheu Clínica Mater Yang e aguarda Duda. Se ninguém do setor assumir, a conversa fica
livre para você às 10:42."* A regra está em `Store.RequireSectorTurn` e vale para os dois caminhos de
assumir (`claim` e `/human`). O prazo vem da regra 1.

## Regras de transferência

O diálogo **Transferir** ganhou o campo **Setor**:

- **Setor sem atendente**: a conversa sai na hora, **sem aceite**, para a equipe do setor, pela mesma
  regra do menu. Quem transferiu **não recebe a conversa de volta sozinha**, nem agora nem na
  redistribuição. Ninguém do setor disponível: a conversa espera no setor, com a prioridade de 10 min.
- **Atendente (com ou sem setor)**: continua dependendo do **aceite** dela. O setor muda só quando ela
  aceita. Quem é do setor aparece primeiro na lista, marcado com ★.
- **Sem setor e sem atendente**: "Deixar na fila", como antes.
- **Reorganizar** (gestão) continua igual.
- Nenhuma transferência manda mensagem ao paciente.

## Iniciar conversa: novo modelo

A Meta reclassificou `semdor_saudacao` como **marketing**. Esse tipo de modelo custa mais e não pode
ser usado para abrir atendimento. Por isso, em 20/10 foi enviado o `semdor_iniciar_atendimento`, na
categoria **utilidade** e ligado a um atendimento concreto:

> Olá, {{1}}! Aqui é a Clínica SemDor, sobre o seu atendimento de {{2}}. Responda esta mensagem para
> darmos continuidade. — botão **Continuar atendimento**

O painel **Iniciar conversa** usa esse modelo assim que a Meta o aprovar. O assunto vem preenchido
com o setor da conversa (ex.: "acupuntura"). Até a aprovação, o painel usa `semdor_retomar_conversa`,
que já está aprovado. A `semdor_saudacao` saiu da lista.

## 🧑‍💻 UX · 🛠️ DX · 🤝 CX

- 🧑‍💻 **UX**:
  - O paciente recebe a mensagem que já conhecia e pode tocar, digitar o número ou escrever do seu jeito.
  - A secretária recebe só o que é do seu setor.
  - Ao transferir, escolhe o setor e não precisa saber quem está de plantão.
  - Quem tenta assumir fora da vez vê o motivo e o horário em que a conversa fica livre.
- 🛠️ **DX**:
  - Uma peça nova, `ReceptionSectors.cs`, com o reconhecimento, a regra de assumir e o encaminhamento ao setor.
  - O menu, a transferência e a redistribuição usam o mesmo `RouteToSector`.
  - O campo `Group` foi adicionado no fim de `MenuOption`, com valor padrão. O campo `Sector` foi adicionado no fim de `TransferRequest`. `Conversation.ReturnAgentId` guarda quem atendeu o ciclo anterior.
  - A lista de setores e as regras vão no `GET /api/clinic` (`sectors`, `rules`).
  - A tela é um módulo só, `reception-settings.js` + `.css`, com funções puras testadas (`reception-settings.test.cjs`).
  - O expediente saiu: há menos código e menos testes para manter.
  - Testes: `SectorRulesTests` (C#), `reception-settings.test.cjs` e casos em `reception-handoffs` e `reception-operations`.
- 🤝 **CX**:
  - Atendimento mais rápido e com a pessoa certa.
  - O tempo de prioridade do setor evita que um paciente espere porque a responsável saiu.
  - O modelo de utilidade é mais barato que o de marketing.
  - Nada sai para o paciente sem configuração: com o menu desligado, tudo funciona como antes.

## O que não foi feito

- **Pular o menu quando a primeira mensagem já diz o setor.** A direção pediu a mensagem na primeira
  mensagem. O reconhecimento vale para a resposta ao menu.
- **Editar os textos ao paciente na tela** ("encaminhado", "de novo"). Pelo pedido de simplicidade,
  eles são fixos no código.
- **Apagar do servidor o calendário de expediente dos relatórios** (`ReceptionCalendar`). Ele está
  desligado: o documento antigo é ignorado e a tela não oferece mais a medição. O código ficou para não
  mexer no histórico já gravado.
- **Avisar o paciente quando a equipe transfere.** Pela regra 3 do CLAUDE.md, a secretária escreve
  quando quiser.

## Só modelos aprovados e sem "Reabrir" (21/10)

- **Modelos**: o CRM mostra **só os modelos aprovados pela Meta** neste número: no seletor da conversa, no
  painel "Iniciar conversa" e em Configurações → Modelos WhatsApp. A biblioteca de rascunhos (12 modelos que
  não existiam na Meta) saiu; o servidor filtra `status = APPROVED` (`RichMessaging.TemplatesDaMeta`).
  Modelos com botão de resposta rápida podem ser enviados à mão; os de Confirmar/Remarcar/Cancelar
  continuam só pela agenda.
- **Modelos novos enviados à Meta em 21/10** (utilidade, em análise; aparecem sozinhos quando aprovados):
  `semdor_retorno_contato` (botão "Continuar atendimento"), `semdor_horario_remarcado`,
  `semdor_falta_reagendar` (botão "Quero reagendar"), `semdor_vaga_disponivel` (botão "Quero este
  horário"), `semdor_informacao_pendente` e `semdor_orcamento`. Com o `semdor_iniciar_atendimento`, são os
  modelos de começar conversa e do dia a dia.
- **Escrever é assumir**: o botão "Reabrir" saiu. Numa conversa concluída, enviar mensagem reabre a
  conversa com quem escreveu; numa conversa sem responsável, ela fica com quem escreveu (com a regra do
  setor e o limite). Conversa de outra pessoa continua pedindo transferência (`Store.TakeForSending`).
- **Aviso da janela**: com a janela de 24 h fechada, o campo dá lugar ao painel "Iniciar conversa", que diz
  que a Meta só deixa começar com um modelo aprovado e já traz a saudação pronta.
