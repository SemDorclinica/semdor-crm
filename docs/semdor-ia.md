# A IA do @SemDor (out/2026, fase 2)

A direção revogou em 22/10/2026 a decisão "a IA saiu do CRM" (registro em
`Clinica/docs/semdor-assistente.md` e `Clinica/docs/conformidade-lgpd.md`, item 10). A IA volta
num papel estreito: ela **só lê e reescreve**. Quem decide é a pessoa, e quem responde com dados
é a clínica, pela ponte.

## O que ela faz

1. **Paciente escreve depois do lembrete** ("quinta não vai dar, tem sexta de tarde?"). Sem a IA,
   esse texto ia para a fila da recepção. Com ela (`ApplyFreeTextAfterReminder` →
   job `ai-intent` → `SemDorIA.LerPacienteAsync` → `FreeTextRead`):
   - **remarcar** vira o MESMO pedido do botão "Remarcar". A preferência que a IA leu vai em
     `ClinicDecision.Note` e aparece no pedido do # Recepção como "Preferência do paciente (lida
     pelo @SemDor)";
   - **qualquer outra coisa**, ou a IA desligada, falhando ou recusando, segue para a fila da
     recepção como antes;
   - **confirmar e cancelar não são aplicados a partir de texto**: continuam pedindo o toque
     explícito no botão (regra 4 do CRM).
2. **A equipe escreve algo que as regras não entendem** ("quem falta me responder pra sexta?").
   O CRM pergunta à ponte se as regras entendem (`StaffAsk.Probe`, sem gravar nada). Só quando a
   resposta é não, a IA reescreve para uma das perguntas conhecidas ("quem não confirmou sexta"),
   e quem responde continua sendo a clínica.

## O que vai à Anthropic

Só o texto da mensagem, a data de hoje e, no caso do paciente, a data e a hora da sessão. Não vão
nome, telefone, ficha nem prontuário. O modelo é o `claude-opus-5-5` (troca por
`CRM_SEMDOR_AI_MODEL`), com esforço baixo, saída presa a um esquema JSON e o fallback padrão do
servidor para recusas. Uma chamada leva até 30 s; passou disso, segue sem IA.

## Como liga

`CRM_SEMDOR_AI_ENABLED=true` e `ANTHROPIC_API_KEY` no `production.env`. Sem os dois, nada muda.

## O que NÃO foi feito

- **A chamada real não foi testada no desenvolvimento**: não havia chave. Os testes usam uma IA
  falsa. O primeiro uso real é ao ligar em produção. Se a chamada falhar, o fluxo é o de sempre,
  e o aviso fica no log (`@SemDor: a leitura pela IA falhou`).
- ~~O chat da equipe nos apps continua só com as regras.~~ Desde Clinica#307 o chat dos apps também
  tem a releitura, **feita aqui** (`SemDorNosAppsWorker`, seção abaixo): a chave continua num
  servidor só (VPS 2), nunca nas máquinas da clínica.
- O contrato com a Anthropic (DPA) e a base legal do art. 33 não são código. Estão pendentes no
  item 10 da conformidade.

## O @SemDor nos apps do Clinica (Clinica#307)

`SemDorNosAppsWorker`, ligado por `CRM_SEMDOR_APPS_ENABLED=true` (com a IA ligada e só depois de a
ponte nova estar na VPS 1):

- a cada 5 s lê pela ponte as perguntas do chat dos apps que as regras não entenderam
  (`StaffQuestions`), reescreve cada uma com `ReescreverEquipeAsync` e devolve (`StaffRewrite`; nulo
  quando a IA falha ou não acha pergunta conhecida — a pessoa recebe a ajuda logo). Quem responde é
  a clínica. Ler a fila é o pulso: sem esta rotina, os apps não prometem releitura;
- a cada minuto manda os avisos "Atenção" (`ReceptionNotices.DoSemDor`) ao sino da Recepção dos
  apps: primeiro nome, assunto e o link `CRM_UI_URL/#inbox/<conversa>`. A lista vai inteira, mesmo
  vazia, para o aviso respondido aqui sumir lá.

Desenho completo, UX · DX · CX e o que não foi feito: `Clinica/docs/semdor-assistente.md`, seção
"IA nos apps".

## 🧑‍💻 UX

O paciente escreve como fala e o pedido chega pronto à recepção, com a preferência dele. A equipe
pergunta do jeito dela no WhatsApp.

## 🛠️ DX

São um serviço (`SemDorIA`, interface `ISemDorIA`), um job novo (`ai-intent`) e dois campos no
contrato, no fim dos records e com padrão. Os testes (`SemDorIATests`) usam uma IA falsa.

## 🤝 CX

O custo é por mensagem de texto livre depois do lembrete e por pergunta não entendida, e é baixo.
O risco é contido: a IA nunca confirma, cancela ou remarca sozinha. Pendente: o DPA com a Anthropic.
