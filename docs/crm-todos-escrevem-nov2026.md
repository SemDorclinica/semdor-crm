# Todos escrevem e o fim do falso "Alguém mexeu nesta conversa" (nov/2026)

Pedido do dono em 23/11/2026, com os diretores passando a usar o CRM dentro do sistema:

1. "Assumir impossibilita outro usuário de enviar mensagem."
2. "Alguém mexeu nesta conversa agora há pouco" aparece sem ninguém ter mexido.

Decisão da direção (entre três opções: todos escrevem, só a direção fura a trava, acabar com o Assumir): **todos escrevem**.

## O que mudou

### 1. Todos escrevem
- **Responder**, **anexar** e **escrever nota interna** valem para toda pessoa da equipe que vê a conversa. Antes, só o responsável podia fazer isso.
- A conversa **continua com o responsável**: o "Minhas" dele não muda.
- A auditoria grava "Respondeu na conversa de Fulana".
- Na tela, o campo de resposta avisa: "Está com Fulana: você responde com o seu nome e a conversa continua com Fulana".
- **Transferir** e **encerrar** continuam sendo só de quem está com a conversa.
- Conversa **sem responsável** fica com quem escreve. Isso não mudou: "escrever é assumir", desde out/2026.
- Onde está:
  - CRM: `Store.TakeForSending`, `Store.AddNote` e o upload de anexo em `Program.cs`;
  - Clinica: `MenuDoWhatsApp`, para a nota e o reenviar, e a tela `ConversasDoWhatsApp.razor`.

### 2. "Alguém mexeu" só quando alguém mexeu
- A `Version` da conversa é a trava contra duas pessoas agirem sobre a mesma conversa com a tela desatualizada. Antes, ela subia a **cada gravação**, inclusive nestes casos:
  - a mensagem do paciente chegando;
  - o "entregue" e o "lido" da Meta;
  - a conclusão do próprio envio;
  - o eco do celular, na coexistência.
- Numa conversa ativa, quase todo clique da secretária levava o 409.
- Agora há duas versões. A `Version` continua subindo a cada gravação, porque a IA e a automação dependem dela para não aprovar um rascunho velho. O aviso de conflito das ações da equipe passou a comparar com a nova `TeamVersion`, que só muda com ação de gente ou da automação: assumir, transferir, encerrar, responder, nota, roteamento.
- A `TeamVersion` também muda quando a mensagem do paciente **muda o estado** da conversa: reabre, troca de dono, de fila ou de modo.
- Onde está:
  - `Store.Save(db, c, bump)`. `Receive`, `Receipts`, `Complete`, o eco da coexistência e a recuperação de envio interrompido gravam com `bump: false`;
  - `Store.CheckTeam` é o 409 das ações da equipe e passa se quem clica já via a última ação de gente;
  - `Check` continua estrito para a IA (`AiReception`, `AiAutomation`).
- Conversas antigas começam com `TeamVersion` zero e usam a versão inteira até a primeira ação nova.

## UX
- A secretária e a direção respondem a qualquer conversa sem pedir transferência e sem esperar quem assumiu.
- O aviso de conflito volta a significar o que diz: outra pessoa da equipe agiu na conversa. Mensagem nova do paciente e recibos aparecem na tela sem derrubar o clique.

## DX
- Nenhuma peça nova, nenhuma rota nova e nenhuma mudança de contrato (`ApiParaOsApps`/`ContratosDoCrm`).
- A regra de quem escreve mora em `TakeForSending`.
- A regra do que conta como "mexeu" mora num parâmetro de `Save`: gravação passiva nova precisa passar `bump: false`.
- Testes:
  - `TodosEscrevemTests` (CRM), com 4 casos;
  - `MenuDoWhatsAppTests` (Clinica), atualizado.

## CX
- Menos paciente esperando porque a conversa "está com alguém".
- Rastro completo de quem respondeu, na auditoria e na própria mensagem, que leva o nome de quem enviou.
- Risco: duas pessoas responderem ao mesmo tempo. Fica visível, porque cada mensagem tem o autor, e o aviso no campo lembra com quem a conversa está.

## O que não foi feito
- **Avisar o responsável** quando outra pessoa responde por ele: fica na auditoria e na linha do tempo, sem notificação.
- **Agenda pela conversa de outra pessoa** (reservar, remarcar, cancelar): continua pedindo ser o responsável (`ClinicBooking`, `ClinicScheduling`). É ação com efeito na agenda, e fica para a revisão de usabilidade (itens 3 e 4 do pedido).
