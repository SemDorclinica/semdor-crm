# Menos mensagens automáticas no começo e no fim do atendimento (nov/2026)

Reclamação do dono, com dois prints de conversas reais: *"Essa confusão de mensagem poluída, sendo
que o atendimento sequer foi iniciado por alguém da clínica"*. Depois, no mesmo pedido: *"Tem que
retirar essa mensagem automática de encerramento do chat"*.

**Regra:** no começo do atendimento sai **no máximo uma** mensagem automática além do menu, e
**nenhuma** quando a equipe já vê a conversa. O encerramento por inatividade continua, mas
**não fala** com o paciente.

## O que aconteceu nos prints (com a causa)

1. **Menu e depois um pedido longo em texto livre.** A busca aproximada de setor "achou" um setor
   no texto e enviou a confirmação de encaminhamento. Depois o paciente tocou em "Clínica SemDor",
   e isso foi ignorado, porque a conversa já esperava a equipe.
2. **Menu e depois várias linhas no lugar da escolha.** O menu foi repetido ("Escolha uma opção da
   lista abaixo"). Na segunda tentativa saiu "Vou encaminhar seu atendimento…", **com a IA
   suspensa**. Além disso, o corpo do menu com botões repetia a lista numerada que os botões já
   mostram.

## O que o paciente recebe agora

| Situação | O paciente recebe |
|---|---|
| Primeira mensagem é saudação ou frase vaga ("Oiii", "Boa noite", "Gostaria de saber os horários") | Só o menu. Com botões, o corpo é a saudação + "Escolha uma opção abaixo." (sem lista numerada). |
| Menu sem botões (SMS ou botões desligados) | O menu com a lista numerada, como antes |
| Toca num botão, manda o número ou uma resposta curta ("acupuntura") | A confirmação do setor, **uma vez por ciclo**. Repetir a escolha não manda de novo. |
| Escreve texto livre no lugar da escolha (inclusive várias linhas seguidas) | **Nada.** A conversa vai para a recepção ("Sem resposta"), e a equipe vê tudo. |
| Manda áudio ou foto no lugar da escolha | **Nada.** A conversa vai para a recepção. |
| Primeira mensagem já é um pedido (4 ou mais palavras de conteúdo) | **Sem menu.** Sai uma única mensagem: "Recebemos sua mensagem! Em instantes nossa equipe continua por aqui." Ela não sai se alguém da equipe escrever antes. |
| Paciente com a opção "Falar com <responsável>" (retenção, mais de 7 dias) | O menu, mesmo com pedido concreto, para não esconder essa opção |
| `CRM_AI_SUSPENDED=true` | Nenhuma mensagem da IA, nem a de passagem para humano |
| A equipe respondeu e o paciente sumiu | Encerra **sem mensagem** depois de 3 h úteis |

"Resposta curta" significa até 40 caracteres, uma linha e até 5 palavras. Só nesses casos a busca
aproximada de setor é usada. Texto maior nunca é "adivinhado" como escolha.

## Onde mora

- `ReceptionRouting.cs`
  - `ShowReceptionMenu`: corpo curto (`Store.MenuCurto`) quando há botões.
  - `ApplyReceptionMenu`: texto livre passa em silêncio para a recepção, e a primeira mensagem
    concreta pula o menu.
  - `PrimeiraMensagem`: o que conta como pedido e como resposta curta.
- `AiAutomation.HandoffAi`: não avisa o paciente com a IA suspensa.
- `EncerramentoPorInatividade.cs`:
  - O aviso, a despedida, os tipos `idle-warn`/`idle-close` e o campo `IdleWarnedAt` **saíram**.
  - `DescartarAvisosAntigos` marca como `skipped` os que ficaram na fila da versão anterior.
- Testes:
  - `MenosMensagensAutomaticasTests.cs` reproduz as duas sequências com dados fictícios.
  - `EncerramentoEAssinaturaTests.cs` cobre o encerramento silencioso.

## UX · DX · CX

- 🧑‍💻 **UX**
  - O paciente vê um menu limpo e não recebe "robô" respondendo por cima de quem vai atender.
  - A secretária recebe a conversa com tudo o que o paciente escreveu, sem mensagem automática no
    meio para explicar.
  - Ela não precisa encerrar à mão quem sumiu, e o paciente não recebe "Atendimento encerrado".
- 🛠️ **DX**
  - Nenhuma peça nova: menos tipos de envio (`idle-warn`, `idle-close`), menos campo
    (`IdleWarnedAt`) e menos caminhos no menu (a repetição e a contagem de tentativas inválidas
    saíram).
  - A regra do que é "pedido" mora num lugar só (`PrimeiraMensagem`), com teste para saudação,
    frase vaga e pedido.
- 🤝 **CX**
  - Parece mais profissional: uma mensagem no máximo antes de alguém da clínica falar, e nenhuma
    no fim.
  - Também há menos mensagens contadas pela Meta.
  - Risco: um pedido escrito no lugar da escolha fica sem setor e cai na recepção, que encaminha à
    mão. Foi uma troca deliberada: errar o setor sozinho era pior.

## O que não foi feito

- **Classificar o setor de texto longo com IA**: não foi feito, porque a IA está suspensa e
  adivinhar o setor foi a causa do print 1.
- **Tornar ajustáveis o limiar de "pedido" (4 palavras) e o prazo de 3 h**: ficam no código até
  alguém pedir (uma porta a menos para errar).
- **Mexer nas conversas já abertas em produção**: as regras valem para as próximas mensagens.
  Aviso ou despedida que estejam na fila não saem.
