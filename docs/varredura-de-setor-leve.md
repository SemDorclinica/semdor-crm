# Varredura de setor mais leve (nov/2026)

> ⚠️ **Dez/2026:** a varredura de distribuição saiu inteira, com a caixa única
> ([`crm-caixa-unica.md`](crm-caixa-unica.md)). O `ReceptionFlowWorker` não entrega mais conversas
> a ninguém. Este documento fica como histórico da medição.

Após a publicação de 24/11 (F2 + #61), o processo do CRM ficou em cerca de 60% de um núcleo. A
média da versão anterior era cerca de 38%.

## Causa (medida em produção, sem reiniciar)

Foram tiradas 40 amostras de pilha com `dotnet-stack` no processo em execução.
- Em 16 delas aparecia `ReceptionFlowWorker.Tick → Store.AssignPendingSpecialtyConversations → Store.All`.
- O resto do tempo era coleta de lixo.

A volta do trabalhador é de 500 ms. Em cada volta, a repetição da distribuição por setor
**desserializava todas as conversas**: são 1.521, com cerca de 19 MB de JSON.

Quando havia alguma conversa esperando setor sem ninguém dele conectado (2 delas, de madrugada),
a volta fazia isto **duas vezes** e ainda abria uma transação de escrita. A tentativa nunca
distribuía ninguém e se repetia o tempo todo.

**Não foi a F2 nem o #61:** a varredura é de out/2026. O custo cresceu com o número de conversas,
e a madrugada com conversa parada leva ao pior caso. A partida lenta (cerca de 75 s) também não é
nova: as partidas de 23/11 levaram 71 s e 78 s.

## O que muda

1. **A repetição roda a cada 15 s**, não a cada 500 ms (`ReceptionFlowWorker.IntervaloDaDistribuicaoPendente`).
   - A escolha do paciente continua distribuindo **na hora**.
   - A repetição só existe para quem escolheu quando ninguém do setor estava conectado, e passa a
     esperar no máximo 15 s depois que alguém entra.
2. **"Há quem esperar?" é perguntado em SQL** (`json_extract`), sem carregar conversa.
3. **A tentativa não se repete igual.** O que a distribuição usa vira uma assinatura:
   - as conversas que esperam e a versão de cada uma;
   - a configuração;
   - quem está conectado;
   - os perfis da equipe;
   - o dia;
   - quantas conversas abertas cada pessoa tem.

   Se a assinatura é a mesma da última tentativa que não distribuiu nada, a tentativa é pulada.

Medido no banco de produção, em leitura: cada consulta SQL levou cerca de 64 ms. Somadas as duas,
a cada 15 s, dá menos de 1% de um núcleo, contra a leitura completa duas a quatro vezes por segundo.

## UX · DX · CX

- 🧑‍💻 **UX**
  - Nada muda na tela.
  - O paciente que esperava setor é entregue até 15 s depois que alguém do setor se conecta.
    Antes era até 0,5 s, o que ninguém percebe na prática.
- 🛠️ **DX**
  - Duas consultas SQL e uma assinatura, em `SpecialtyAssignment.cs`.
  - O teste `SemNinguemParaReceberAVarreduraNaoRecarregaTudoACadaVolta` trava o comportamento:
    5 voltas sem mudança fazem 1 tentativa só.
  - Se surgir algo novo de que a distribuição dependa, inclua na assinatura (`AssinaturaDaDistribuicao`).
- 🤝 **CX**
  - Menos CPU na VPS 2, que é dividida com o resto. Sem risco de dado: a distribuição é a mesma.

## O que não foi feito

- **Partida de cerca de 75 s**: a correção aqui não a encurta, porque o tempo não é novo. Precisa
  de outra medida, e ainda não se mediu onde ele vai.
- **Trocar `Store.All` nas demais telas e rotas**: elas rodam por pedido, não em laço. Ficam como
  estão até alguma aparecer numa medição.
