# Menu dos setores, regras de assumir e de transferir (out/2026)

Pedido da direção para a entrada em produção. A primeira mensagem do paciente recebe a mesma
mensagem do CRM antigo. A Clínica SemDor foi dividida em duas, para cada setor ter a sua equipe:

| Nº | Opção no WhatsApp | Descrição | Especialidade | Clínica (filtro) |
| --- | --- | --- | --- | --- |
| 1 | Clínica SemDor | Clínica da dor, bloqueio simpático venoso e infiltrações | ClinicaDaDor | Clínica SemDor |
| 2 | SemDor Acupuntura | Acupuntura na Clínica SemDor | Acupuntura | Clínica SemDor |
| 3 | Clínica Mater Yang | Infertilidade e suplementação para gestação | — | Clínica Mater Yang |
| 4 | Outras especialidades | Geriatria, ginecologia, psiquiatria e endocrinologia | — | Outras especialidades |

Para aplicar: **Configurações → Atendimento → "Menu dos 4 setores SemDor"**. Depois, escolha em cada opção
quem responde por ela (responsável e cobertura), marque **Menu ativo** e salve. Quem já respondia por
uma especialidade continua respondendo: o preset casa a opção pelo texto ou pelo código da especialidade.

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
| **Primeiros 10 min de espera** | Só a equipe do setor e a gestão (admin/supervisor) podem clicar em **Assumir** |
| **Depois de 10 min** | Qualquer atendente pode assumir; o paciente não fica sem resposta |
| Fora do expediente | Ninguém recebe automaticamente; quem estiver trabalhando pode assumir |
| Setor sem responsável cadastrado | Qualquer atendente assume a qualquer momento |

A atendente fora do setor que tenta assumir cedo vê o motivo e o horário em que a conversa fica livre:
*"Este paciente escolheu Clínica Mater Yang e aguarda Duda. Se ninguém do setor assumir, a conversa fica
livre para você às 10:42."* A regra está em `Store.RequireSectorTurn` e vale para os dois caminhos de
assumir (`claim` e `/human`). O prazo é `Store.SectorPriority`.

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
  - O campo `Group` foi adicionado no fim de `MenuOption`, com valor padrão. O campo `Sector` foi adicionado no fim de `TransferRequest`.
  - A lista de setores vai no `GET /api/clinic` (`sectors`).
  - Testes: `SectorRulesTests` (C#) e dois casos novos em `reception-handoffs.test.cjs`.
- 🤝 **CX**:
  - Atendimento mais rápido e com a pessoa certa.
  - O tempo de prioridade do setor evita que um paciente espere porque a responsável saiu.
  - O modelo de utilidade é mais barato que o de marketing.
  - Nada sai para o paciente sem configuração: com o menu desligado, tudo funciona como antes.

## O que não foi feito

- **Pular o menu quando a primeira mensagem já diz o setor.** A direção pediu a mensagem na primeira
  mensagem. O reconhecimento vale para a resposta ao menu.
- **Tempo de prioridade configurável na tela.** São 10 min fixos (`SectorPriority`) até a operação
  mostrar que precisa de outro valor.
- **Avisar o paciente quando a equipe transfere.** Pela regra 3 do CLAUDE.md, a secretária escreve
  quando quiser.
