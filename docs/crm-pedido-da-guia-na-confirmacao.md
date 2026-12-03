# Pedido da guia na confirmação da presença (dez/2026)

**Decisão da direção:** a guia do convênio não se cobra no balcão ("gera amadorismo"). Ela chega pelo
WhatsApp, antes do atendimento, e cai na fila "Guias a receber" da Recepção.

## O que foi feito

Quando o paciente toca **Confirmar** no lembrete, o CRM já respondia "Presença confirmada. A clínica
agradece." Agora, se o paciente **deve guia** e a clínica **ligou** o pedido, a mesma resposta termina
com: *"Para o atendimento pelo convênio, envie por aqui a foto da guia autorizada."*

- Quem diz que o paciente deve guia é o **Clinica**: o snapshot da ponte traz `PendingGuides` por
  horário, com a mesma conta da fila "Guias a receber" (`PendenciaService`). O CRM não recalcula nada.
- O interruptor fica em **Automação → "Pedir a guia ao confirmar"** e nasce **desligado**
  (`ClinicFlowConfig.GuideRequestEnabled`). Sem ligar, nada muda.
- A frase mora num lugar só: `ClinicFlow.RespostaDaDecisao(status, pedirGuia)`, com teste.
- A foto que o paciente manda entra na conversa como qualquer anexo; a recepção a confere e dá a baixa
  no Clinica. O CRM não lê a guia nem dá baixa sozinho.

## As opções comparadas

| opção | 🧑‍💻 UX | 🛠️ DX | 🤝 CX |
|---|---|---|---|
| **A. Pedir no balcão** (como era) | fila no balcão, paciente procurando papel | nada novo | a direção recusou: passa amadorismo |
| **B. Mensagem própria, 24 h antes** | chega mesmo a quem não confirma | exige **modelo novo aprovado pela Meta** (mensagem iniciada pela clínica) e mais um envio por paciente | custo por mensagem e semanas de aprovação |
| **C. Na resposta da confirmação** (feita) | uma mensagem só, no momento em que o paciente está com o celular na mão | um campo no contrato, uma função, um interruptor | sem modelo novo, sem custo extra: a janela de 24 h já está aberta pela resposta dele |

Recomendada e feita: **C**. A **B** continua possível depois, se a clínica quiser alcançar quem não
confirma — ela depende de a direção aprovar o texto e cadastrar o modelo na Meta.

## 🧑‍💻 UX

O paciente recebe uma mensagem, não duas. A secretária não digita o pedido: ele sai sozinho, só para
quem deve. Se a leitura das guias falhar na ponte, o lembrete e a confirmação seguem normais, sem o
pedido.

## 🛠️ DX

- `ClinicContracts.cs` ganhou `PendingGuides` no fim do record, com padrão zero — idêntico nos dois
  repositórios. Ponte antiga com CRM novo (ou o contrário) continua funcionando: o campo vale zero.
- `PendingGuides` **não entra na revisão** do horário: guia baixada não invalida a resposta do paciente.
- Testes: `ConfirmacaoPedeAGuiaSoQuandoLigadoEDevendo`, `SoAConfirmacaoPedeAGuia` (CRM) e
  `SnapshotCarriesHowManyGuidesThePatientOwes` (ponte, no Clinica).

## 🤝 CX

Nenhum custo novo de mensagem. Desligado por padrão: a gestora liga quando a recepção estiver pronta
para conferir as fotos. Para voltar atrás, basta desligar o interruptor.

## O que NÃO foi feito, e por quê

- **Pesquisa de satisfação depois da consulta** e **"sentimos sua falta, quer remarcar?"**: são
  mensagens iniciadas pela clínica fora da janela de 24 h. Precisam de **modelos novos aprovados pela
  Meta** e de texto aprovado pela direção. Não foram construídas para não prometer o que não sai.
- **Ler a guia da foto** (número, validade): a recepção confere; nada é dado como recebido sozinho.
- **Pedido por SMS**: SMS é cobrado por parte e não recebe foto.
