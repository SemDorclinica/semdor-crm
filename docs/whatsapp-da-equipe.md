# A equipe pergunta ao sistema pelo WhatsApp da clínica (out/2026)

O pedido da direção: *"eu (Lucas) envio uma mensagem para o WhatsApp da clínica: qual a minha agenda
de hoje? O sistema busca na ponte e me responde com a agenda."*

## Como funciona

1. No Clinica, a direção cadastra o **celular para o WhatsApp do sistema** no usuário (Gerente →
   Acessos → usuário). A lista desses números vem da ponte (`GET /crm/v1/staff/numbers`), relida a
   cada 2 minutos.
2. Quando chega a mensagem pela Meta, o webhook separa quem é da equipe (`StaffWhatsApp.Separar`,
   antes do `Store.Receive`). A mensagem da equipe **não abre conversa de paciente** e não aparece na
   caixa de entrada.
3. O CRM pergunta à ponte (`POST /crm/v1/staff/ask`). Ela responde em nome daquele login, com as
   regras do Sistema SemDor do Clinica, e a resposta sai pelo mesmo WhatsApp.
4. O pedido à recepção escrito ("remarcar Maria 24/10 10h") nasce no Clinica, no `# Recepção` dos
   apps. Quando a recepção conclui, o desfecho volta pelo WhatsApp (`GET /crm/v1/staff/notices` e
   `POST …/ack`, conferidos a cada minuto).

Regras e textos moram no Clinica (`docs/sistema-semdor-e-pedidos-a-recepcao.md`). Aqui o CRM só
encaminha.

**Liga com `CRM_STAFF_WHATSAPP_ENABLED=true`.** Precisa também da Meta (`META_WA_*`) e da ponte
(`CRM_CLINIC_URL`/`KEY`). Desligado, a mensagem segue como paciente.

## O chat da equipe saiu do CRM

Na primeira versão (PR 30), o chat da equipe e o Sistema SemDor abriam num painel "Equipe" do
CRM, e os pedidos entravam no sino. A direção decidiu: o chat fica nos apps, e o CRM sai dele. O
painel, as rotas `/api/team/*`, o `TeamChat` e os pedidos no sino foram removidos inteiros (regra 3).

## 🧑‍💻 UX

- O médico pergunta do celular, sem abrir sistema nenhum, e recebe a resposta em segundos.
- A secretária não vê na caixa de entrada as mensagens que a equipe manda ao sistema.
- Com a ponte fora do ar, a resposta diz que não deu para consultar. Ela nunca fica em silêncio.

## 🛠️ DX

- Uma peça nova: `StaffWhatsApp.cs`, que separa as mensagens, responde por fila e leva os avisos. Os testes estão em
  `StaffWhatsAppTests`.
- A chave do número (`StaffPhone.Key`) repete a regra do Clinica (`TelefoneDaEquipe.Chave`): repõe o
  nono dígito que a Meta às vezes tira. Se uma das duas mudar, a outra muda junto.
- Deduplicação: a mesma tabela `incoming`, com remetente `staff:{número}`. Repetição da Meta não
  pergunta duas vezes. Se o CRM reiniciar com a fila cheia, a mensagem é perdida (não volta como
  paciente).

## 🤝 CX

- Custo zero: o mesmo número e a mesma conta da Meta.
- ⚠️ A agenda (nome do paciente, horário, procedimento) vai ao celular da pessoa pela Meta. É o mesmo
  canal que a clínica já usa com os pacientes, e não leva prontuário. A direção escolhe, um a um, quem
  recebe.
- ⚠️ **Janela de 24 h**: o desfecho de um pedido só sai pelo WhatsApp se a pessoa escreveu à clínica
  nas últimas 24 h. Fora dela, ele fica no chat do app. Para sair sempre, falta um modelo aprovado
  na Meta.

## O que NÃO foi feito

- Botões e listas interativas do WhatsApp: a resposta é texto, e o pedido sai de uma frase.
- Áudio e foto da equipe: a resposta pede texto.
- Modelo da Meta para o aviso fora da janela de 24 h: depende de aprovação na Meta.
