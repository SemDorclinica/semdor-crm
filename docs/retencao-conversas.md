# Conversas da retenção: um número só, duas caixas (nov/2026)

Pedido da direção: a Patrycia (gerente) cuida da retenção, todo por WhatsApp. A Flávia (secretária)
atende o que chega pela recepção. As duas usam **o mesmo número** e não devem ver nem pegar as
conversas uma da outra. O código fica em `src/Clinica.Crm/RetentionRouting.cs`, e os testes em
`tests/Clinica.Crm.Tests/RetentionRoutingTests.cs`.

## A regra

O caso de retenção começa quando o **convite sai pelo modo Retenção do app**. O app já marca esse
envio com `AppReply.ContactRecordedByApp`, e o contrato não mudou. Nesse envio, a conversa vai para a
fila **Retenção** e o caso fica com quem enviou por `RetentionCaseDays` (30 dias). Cada nova mensagem
dela renova o prazo.

Cada paciente tem **uma conversa só** por número. Então a pergunta é sempre "de quem é a conversa
agora". Quando o paciente escreve:

| Situação | Para onde vai |
|---|---|
| A conversa está aberta | Fica com quem está atendendo, como sempre |
| Concluída, e a última mensagem da equipe foi de quem cuida da retenção, há até 7 dias (`RetentionReplyDays`) | Volta para ela, sem o menu, mesmo se ela não estiver conectada |
| Concluída, caso aberto, mas o paciente escreve por conta própria | O menu de sempre, com **"0. Falar com {nome}"** no topo. Escolhendo 0 (ou tocando na opção), vai para ela e o paciente recebe "Sua conversa continua com *{nome}*". Escolhendo um setor, segue para a recepção, e o caso continua aberto |
| Sem caso, ou caso vencido | Nada muda |

Os botões do lembrete (confirmar, cancelar, remarcar) continuam valendo nas conversas da Retenção.
As regras de palavra-chave não tiram da Retenção uma conversa que voltou para quem cuida.

## O que configurar na produção

1. **Equipe:** marque a fila **Retenção** no perfil da Patrycia. Quem tem perfil de administrador ou
   supervisor já vê tudo.
   - Perfis nunca salvos nascem **sem** a fila Retenção (`TeamProfile.Queues`).
   - Perfis já salvos mantêm as filas que tinham.
   - Confira que a Flávia **não** tem a Retenção, e que ela não é supervisora, porque supervisor vê todas as filas.
2. **Menu:** com a saída da Rayssa, os quatro setores passam a ter a Flávia como responsável
   (Configurações → Atendimento).

## 🧑‍💻 UX

- A Flávia não vê as conversas da retenção, e a Patrycia recebe de volta as respostas aos convites dela.
- O paciente que responde à Patrycia não passa pelo menu.
- O paciente que escreve sobre outro assunto escolhe com quem falar, e não precisa repetir nada quando a conversa troca de mãos.
- Para passar a conversa adiante, as duas usam a transferência que já existe. A fila Retenção aparece na lista de filas dos apps e do CRM.

## 🛠️ DX

- Uma fila nova, dois campos na conversa (`RetentionAgentId`, `RetentionUntil`) e um arquivo de regra.
- Quatro pontos de ligação: o envio (`Reserve`), o recebimento (`Receive`), a montagem do menu (`ShowReceptionMenu`) e a escolha no menu (`ApplyReceptionMenu`).
- O contrato com os apps (`ApiParaOsApps.cs`) **não mudou**. O SHA-256 é o mesmo.
- A opção usa a chave `0`, que não colide com os setores (1 a 9). Na página de submenu, o `0` continua sendo "Voltar ao início": a opção da retenção só aparece na primeira página.

## 🤝 CX

- Um número só: o paciente fala com a clínica que já conhece, e a separação é de quem atende, não de canal.
- Nenhuma mensagem nova sem pedido: o único texto automático é a confirmação quando o paciente escolhe a opção 0.
- Sem custo novo.

## O que não foi feito, e por quê

- **Encerrar o caso quando o paciente volta.** O CRM não sabe da agenda nesse momento. O caso vence
  sozinho em 30 dias sem mensagem de quem cuida. Encerrar pelo app é passo do módulo de Retenção (Fase 1).
- **Aviso à Patrycia quando o paciente escolhe um setor.** Ela vê na ficha 360 do módulo, que ainda não existe.
- **A regra de retorno ao setor** (paciente que volta em até 7 dias vai ao setor anterior sem menu)
  continua valendo antes da opção 0. Quem acabou de ser atendido pela recepção volta para a recepção.
