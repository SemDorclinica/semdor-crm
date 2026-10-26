# Auditoria do atendimento no app do Gerente (26/10/2026)

Pedido da direção: há dúvida sobre a qualidade do atendimento das secretárias no WhatsApp. A auditoria
manual já existia no CRM web (página Auditoria, `QualityAudit.cs`: cinco critérios, evidência por mensagem,
devolutiva e plano de ação), mas a gerente trabalha no app do Gerente e teria de ler conversa por conversa.

## Decisão (opção B, aprovada)

| | A. Só levar ao app | **B. A + o @SemDor pré-avalia (escolhida)** | C. A IA dá a nota sozinha |
|---|---|---|---|
| UX | A gerente lê tudo | Recebe o rascunho com as mensagens citadas; ~1 min por conversa | Zero esforço, notas sem revisão |
| DX | Reaproveita | Reaproveita + uma função do @SemDor e uma rodada por hora | Igual à B, com mais volume |
| CX | Justo, pouco usado | Justo (decide a gerente), custo baixo | Risco de injustiça e custo maior |

## O que entra

- **Painel por secretária** (`GET /api/quality/painel?dias=7|30`, sem IA): conversas atendidas, mediana da
  primeira resposta em minutos ÚTEIS (seg–sex 7h–19h, sáb 7h–13h, o mesmo expediente do encerramento por
  inatividade), quantas em até 15 min, esperando agora, resolvidas, sem retorno do paciente, transferências,
  avaliações finais e média, e o que espera a gerente. Só perfil `attendant` entra: a gestão não se audita.
- **Amostra da semana** (`AuditoriaSemanalWorker`, a cada hora): conversas encerradas nos últimos 7 dias em que
  a secretária escreveu no último ciclo. Primeiro as com sinal (reclamação/pedido de esclarecimento, encerrada
  com mensagem sem resposta, espera de 60+ min úteis), depois sorteio, até `CRM_QUALITY_SAMPLE` por secretária
  (padrão 5). Fica na tabela `quality_picks`; a mesma conversa não entra duas vezes para a mesma pessoa.
- **Rascunho do @SemDor** (`ISemDorAuditoria`, `SemDorIA.Auditoria.cs`): só o último ciclo, numerado, com quem
  falou e números/e-mails mascarados. O modelo devolve nota -1..2, motivo e as mensagens citadas por critério.
  Evidência que não é da conversa sai; Cordialidade e Clareza sem mensagem da própria secretária viram "não
  avaliável". Guardado como versão 1 com `ReviewerId = "semdor"`, `State = "draft"`. Até 10 por rodada, duas
  tentativas por conversa.
- **Evolução** (`GET /api/quality/evolucao?semanas=8`, 4 a 26): por secretária e por semana (segunda a domingo), conversas,
  mediana e prazo da 1ª resposta e a média das avaliações finais sobre as conversas ENCERRADAS na semana — mostra se a
  devolutiva faz efeito. A semana corrente vem por último, parcial.
- **Fila** (`GET /api/quality/fila`): as escolhidas dos últimos 30 dias, "para-conferir" primeiro.
- **A avaliação da gerente** continua sendo o `POST /api/quality` de sempre (`Save`): é ele que dá a nota final.

Liga com `CRM_QUALITY_SEMDOR_ENABLED=true` (e o @SemDor ligado). Sem a variável o painel e a fila funcionam,
mas nada é escolhido nem pré-avaliado.

## UX · DX · CX

- 🧑‍💻 **UX** — a gerente vê, no app que já usa, como cada secretária atende e recebe por semana poucas
  conversas já pré-avaliadas, cada nota com a mensagem que a prova; confirma ou corrige.
- 🛠️ **DX** — um arquivo de regra (`AuditoriaDoAtendimento.cs`), uma função de IA separada
  (`ISemDorAuditoria`, sem mexer nos falsos do `ISemDorSecretaria`), dois GET novos no contrato e testes em
  `AuditoriaDoAtendimentoTests` e `ApiParaOsAppsTests`.
- 🤝 **CX** — a nota que vale é humana; custo de IA pequeno (5 conversas por secretária por semana). Combinar com
  as secretárias que o atendimento é auditado.

## O que não foi feito

- Aviso no sino da gerente quando um paciente reclama: a etiqueta de atenção do @SemDor já chega à Recepção;
  levar ao Gerente fica para depois.
- Tempos e cota nas Configurações: ficam em variável até a direção pedir.
