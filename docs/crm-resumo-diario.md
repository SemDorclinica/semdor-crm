# O resumo diário do CRM para a direção (out/2026, caminho A)

A direção da clínica pediu para ver, na Mesa da direção do Gerente, como está o atendimento pelo
CRM: conversas, tempo de resposta, confirmações e SMS. Ela escolheu o **caminho A**. O CRM
calcula o resumo do dia e manda à ponte. A ponte grava no banco da clínica e o Gerente lê de lá.
O CRM continua sem ler o banco da clínica, e o Gerente continua sem chamar o CRM.

## O que sai

São só contagens, sem nome, telefone ou texto de mensagem (`CrmDailySummary`, em
`ClinicContracts.cs`):

- conversas iniciadas, encerradas e abertas no fim do dia (hoje: agora);
- mensagens recebidas e enviadas (as que falharam não contam);
- **mediana do tempo até a primeira resposta da recepção**, com a base (quantas respostas
  entraram nela). Sem nenhuma resposta humana no dia ela vai NULA, nunca zero;
- SMS aceitos pelo provedor, os segmentos deles (`SmsChannel.Segments`) e os que falharam;
- lembretes de confirmação enviados no dia e quantos deles o paciente respondeu, mesmo que no dia
  seguinte;
- desfechos registrados no dia: resolvido (inclui "orientação prestada"), agendado e sem retorno.

"Atendimento" e "primeira resposta" são os ciclos de `ServiceMetrics.Calculate`, os mesmos da
tela de indicadores. O dia vai da meia-noite à meia-noite de São Paulo.

## Quando sai

`DailySummaryWorker` roda a cada 30 min e manda **ontem e hoje**. Mandar ontem de novo é o que
fecha o dia: o último envio antes da meia-noite é parcial. A ponte só troca a linha por um
cálculo mais novo, então um envio que chega fora de ordem não estraga o dia fechado. Uma falha
fica no log, e a próxima rodada manda de novo.

**Liga com `CRM_DAILY_SUMMARY_ENABLED=true`.** Sem a variável, nada sai. A ponte do Clinica
precisa estar atualizada antes (rota `/crm/v1/summary/daily`). Com uma ponte antiga, o envio
leva 404 e só fica no log.

## O que não foi feito, e por quê

- **Custo em reais.** O CRM não guarda o preço da Brevo. Por isso sai o número de segmentos,
  que é o que ela cobra.
- **Mediana da semana.** Com uma mediana por dia, a da semana não se calcula. O Gerente mostra
  a média das medianas, pesada pela base, e diz isso.

## 🧑‍💻 UX · 🛠️ DX · 🤝 CX

- 🧑‍💻 **UX**: nada muda para a secretária. A direção vê o atendimento sem abrir o CRM.
- 🛠️ **DX**:
  - O cálculo é puro (`DailySummary.Compute`) e tem `DailySummaryTests`.
  - O envio segue o padrão do `ClinicTeamWorker`.
  - O contrato entrou no fim do `ClinicContracts.cs`, idêntico ao do Clinica.
- 🤝 **CX**:
  - São duas chamadas pequenas pelo túnel a cada 30 min.
  - Nenhum dado de paciente sai.
  - Nada liga sozinho.
