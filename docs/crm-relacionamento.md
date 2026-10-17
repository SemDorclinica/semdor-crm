# Relacionamento: as filas da recepção dentro do CRM (out/2026)

A direção pediu uma tela de onde as secretárias confiram tudo o que é de relacionamento com o
paciente, sem abrir o Clinica:

- quem **não vem há 15, 20 ou 30 dias**;
- quem é **novo no BSV**;
- quem tem **consulta a renovar**.

A tela fica em **CRM → Relacionamento**, ao lado de "Meu dia".

## 1. O que a tela mostra

Três abas, cada uma com a contagem no rótulo:

| Aba | Quem entra (regra do Clinica) | O que a linha diz |
|---|---|---|
| **Sem vir** | Última sessão realizada (de qualquer modalidade, sem estorno) há 15 dias ou mais, até um ano, **e sem horário marcado**. Quem tem sessão futura não sumiu. | "22 dias sem vir", a última modalidade e a data, o total de sessões na clínica |
| **Novo no BSV** | Indicado para o BSV pelo profissional (acompanhamento "Novo BSV" aberto) que ainda não fez a 1ª sessão, **ou** quem fez a 1ª sessão de BSV nos últimos 30 dias | Quem indicou e quando, ou quando começou e quantas sessões de BSV, e se a próxima está marcada |
| **Consulta a renovar** | Consulta já emitida, vencida ou vencendo dentro da janela de alerta, pela MESMA regra da agenda do balcão (`ConsultaService`, `ARenovar`) | A mesma frase da agenda ("Consulta vencida em 08/10/2026 — renove antes de faturar.") |

Na aba **Sem vir** há as faixas pedidas: **Todos (15+)**, **15 a 19 dias**, **20 a 29 dias** e
**30 dias ou mais**. Em todas as abas: busca por nome (sem acento), telefone ou convênio.

Cada linha leva:

- **Ligar** (`tel:`) — no celular ou softphone, liga na hora;
- **Pôr na fila de ligação** — cria o pedido em **Retornos e recuperação**, atribuído a quem
  clicou, com o motivo pronto ("Não vem há 22 dias. Última sessão…") e prazo, tentativas e
  resultado. Se o paciente já tem pedido aberto, o motivo é somado a ele: o segundo clique não
  abre outro;
- **Ver na fila** quando o pedido já existe (com quem está e quantas tentativas);
- **Abrir conversa** quando já há conversa por WhatsApp ou SMS com aquele telefone — é de lá que
  a secretária marca, remarca ou cancela na agenda;
- selos: **Na agenda: dd/mm hh:mm**, **Só ligação** (sem autorização de comunicação no cadastro;
  não vale para a consulta a renovar, que é aviso do próprio atendimento) e **Telefone
  compartilhado** (conferir quem atende antes de falar de saúde).

Os quatro números do topo: sem vir há 15+, novos no BSV, consultas a renovar e **ninguém ligou
ainda** (sem pedido na fila e sem horário).

## 2. Como funciona

```
Clinica (banco)  ──  ponte /crm/relationship  ──  CRM /api/relationship  ──  tela
                     regras do Clinica             + fila de ligação e conversa
```

- A ponte (`ClinicRelationshipBridge`, no repositório Clinica) monta as três filas. O CRM **não
  recalcula** "sumido", "novo no BSV" nem "consulta a renovar".
- O CRM junta o que só ele sabe: pedido de ligação aberto e conversa para o mesmo telefone
  (`RelationshipBoard`).
- O CRM guarda a resposta da clínica por **um minuto** (o botão "Atualizar com a clínica" força a
  leitura). Trocar de aba não pesa no banco da clínica.
- "Pôr na fila" não confia no navegador: o paciente é procurado na lista lida da clínica. Se ele
  saiu da lista (marcou horário, por exemplo), a resposta é "Atualize a tela".
- Falha de leitura aparece **escrita** ("Não foi possível consultar o sistema da clínica agora"),
  nunca como lista vazia — "ninguém sumiu" e "não deu para ler" são respostas diferentes.

## 3. Opções consideradas

| Opção | 🧑‍💻 UX | 🛠️ DX | 🤝 CX |
|---|---|---|---|
| **A. Ampliar a tela de Recall que já existe** | Mistura a fila de ligação com a automação de mensagens de recall, que é configuração da gestão | Uma tela com duas responsabilidades | Risco de alguém disparar recall achando que está só olhando |
| **B. Calcular as listas no CRM a partir do snapshot da agenda** | Igual para quem usa | Segunda regra de "sumido" e de "consulta a renovar", divergindo da agenda do balcão na primeira correção | A recepção veria um número no CRM e outro no Clinica |
| **C. (escolhida) Tela própria, listas da ponte, ação pela fila de ligação existente** | Uma tela para conferir, um clique para ligar ou pôr na fila, a mesma fila de sempre para registrar tentativas | Uma rota de leitura na ponte, uma classe no CRM, uma página; nenhuma regra copiada | Os mesmos números do Clinica; nada é enviado sozinho; nenhuma mensagem de marketing |

## 4. UX · DX · CX

- 🧑‍💻 **UX** — a secretária confere as três filas sem trocar de sistema. Cada linha diz o
  próximo passo ("Ninguém ligou ainda", "Na fila de ligação · Ana · 2 tentativas", "Horário
  marcado"). A ligação continua registrada em "Retornos e recuperação", que ela já conhece.
- 🛠️ **DX** — regra no Clinica, atrás da ponte (testes em `tests/Clinica.Tests/PonteCrm/
  PonteClinicRelationshipTests.cs`, também no Postgres); junção e fila no CRM
  (`tests/Clinica.Crm.Tests/RelationshipTests.cs`); filtros e faixas em `wwwroot/relationship.js`
  (`tests/relationship.test.cjs`). Contrato novo (`RelationshipEntry`, `RelationshipSnapshot`) no
  fim do `ClinicContracts.cs`, idêntico nos dois repositórios.
- 🤝 **CX** — o paciente que sumiu volta a ter dono e prazo; a consulta vencida é cobrada antes
  de virar glosa; nenhum SMS é gasto por esta tela (ela não envia nada sozinha).

## 5. O que NÃO foi feito, e por quê

- **Envio em massa a partir das listas** — não. O CRM não é ferramenta de marketing; o contato é
  um a um, por ligação ou na conversa.
- **Faixas configuráveis (ex.: 45 dias)** — as três pedidas cobrem o pedido; a lista "Todos"
  vai até um ano. Se a clínica pedir outra faixa, é uma linha em `relationship.js`.
- **Marcar direto da linha sem conversa** — a marcação do CRM vive na conversa (é lá que a
  confirmação com o paciente e o recibo ficam registrados). Sem conversa, a secretária liga.
- **Aniversariantes e pacotes com saldo** — não foram pedidos agora; a ponte aceita listas novas
  pelo mesmo campo `List`.
