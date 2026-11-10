# Pedido de liberação de consulta — o modelo de mensagem para a gerência (nov/2026)

A trava de consulta do convênio mora no Clinica (`Clinica/docs/trava-de-consulta.md`): quando a
recepção pede para marcar uma consulta antes do prazo do convênio, o pedido vai ao WhatsApp da
gerência, que responde liberando ou negando. O CRM só **entrega** — as regras, o texto e a
decisão são do Clinica, atrás da ponte.

O que mudou aqui: o aviso à equipe (`StaffNotice`) pode pedir um **modelo aprovado da Meta**. É
o que faz o pedido chegar **fora da janela de 24 h** — a gerência não escreve ao número da
clínica todo dia, e mensagem livre fora da janela é recusada.

## O modelo a cadastrar na Meta

Em Meta Business › WhatsApp › Modelos de mensagem, na conta do número da clínica:

- **Nome:** `liberacao_de_consulta` (exatamente assim — é por ele que o CRM procura)
- **Categoria:** Utilidade · **Idioma:** Português (BR)
- **Cabeçalho:** nenhum
- **Corpo** (sete campos):

```text
Pedido de liberação nº {{1}}: consulta antes do prazo do convênio.

Paciente: {{2}}
Convênio: {{3}}
Última consulta: {{4}}
Nova consulta pedida: {{5}}
Motivo: {{6}}
Pedido por: {{7}}

Toque em Liberar ou Negar. Sem resposta, o pedido expira e nada é marcado.
```

- **Botões:** dois de **resposta rápida**, nesta ordem: `Liberar` e `Negar`
- **Exemplos para a aprovação** (a Meta pede um por campo): `12` · `Mariane Carvalho` ·
  `Sul América (uma consulta a cada 15 dias)` · `10/11/2026, atendimento 2026-000123` ·
  `15/11/2026 às 14:00, com Dra. Patrícia` · `Retorno com exames, pedido da médica` · `Rayssa`

### Enviar para aprovação pela VPS 2

Em vez de cadastrar à mão no WhatsApp Manager, o modelo pode ser enviado à Meta pela API, da
VPS 2 — é lá que estão o token e a conta (`/etc/semdor-crm/production.env`). O script não
guarda nem imprime segredo, e não envia nada sem `--enviar`:

```text
sudo python3 tools/enviar-modelo-liberacao.py              # só mostra o que seria enviado
sudo python3 tools/enviar-modelo-liberacao.py --situacao   # como o modelo está na Meta hoje
sudo python3 tools/enviar-modelo-liberacao.py --enviar     # envia para aprovação
```

É um arquivo só, sem dependências (Python 3 da própria VPS): se o repositório não estiver lá,
basta copiar `tools/enviar-modelo-liberacao.py`. Se o modelo já existir na conta, ele não envia
de novo. O token precisa da permissão `whatsapp_business_management` — a mesma que o CRM já usa
para listar os modelos.

O corpo é o mesmo texto de `LiberacaoDeTravaRegras.CorpoDoModelo`, no Clinica, onde um teste
confere que os campos casam com o que o código manda. **Mudar o número de campos no modelo sem
mudar o código faz o pedido voltar a sair como texto livre.**

## Como funciona

1. O CRM lê `GET /crm/v1/staff/notices` a cada minuto (como já fazia). O aviso do pedido de
   liberação vem com `Template`, `Parameters` (os sete valores) e `ButtonPayloads`
   (`liberar N`, `negar N`).
2. `StaffWhatsApp.EnviarModelo` procura, entre os modelos **aprovados** da conta, um com esse
   nome, o mesmo número de campos e de botões. Achou: envia como modelo. Não achou (ou o
   catálogo da Meta não respondeu): envia o `Text` do aviso, como mensagem livre — o
   comportamento anterior.
3. A gerência toca em **Liberar** ou **Negar**. A Meta devolve o payload do botão como texto
   (`liberar 12`), que já segue pelo caminho da equipe (`StaffAsk`) até a ponte. Também vale
   digitar "sim", "não", "liberar 12", "negar 12 motivo".
4. Liberado, o Clinica marca o horário pela agenda. **A confirmação ao paciente é a "mensagem ao
   marcar" que o CRM já manda** (Automação › mensagem ao marcar, com o modelo de agendamento):
   o horário liberado é um horário novo na agenda como outro qualquer. Não há mensagem própria.

### 🧑‍💻 UX
A gerência recebe o pedido mesmo sem ter falado com o número da clínica no dia, lê os dados da
consulta e decide com **um toque**. O paciente recebe a mesma mensagem de agendamento de sempre
— uma só, com o texto que ele já conhece. A secretária não muda de sistema: pede e recebe o
desfecho no app da Recepção.

### 🛠️ DX
- Uma peça nova: `StaffWhatsApp.EnviarModelo` (e a propriedade `Modelos`, que os testes trocam
  por uma lista). Nenhuma regra de negócio aqui — só "o conteúdo cabe no modelo aprovado?".
- Contrato: `StaffNotice` ganhou três campos **no fim, com valor padrão** (`Template`,
  `Parameters`, `ButtonPayloads`); `ClinicContracts.cs` continua idêntico nos dois repositórios.
  Ponte antiga com CRM novo (ou o contrário) segue funcionando: sem os campos, é texto livre.
- Testes: `StaffWhatsAppTests` — modelo aprovado, modelo com campos diferentes, catálogo fora do
  ar e o toque no botão chegando à ponte.

### 🤝 CX
- **Sem o modelo aprovado nada quebra**: o pedido sai como texto (só chega dentro da janela de
  24 h) e continua na conversa com o sistema, no app. O log do CRM diz que o modelo não foi
  achado.
- Custo: mensagem de modelo de **utilidade** é cobrada pela Meta por conversa iniciada pela
  empresa — uma por pedido de liberação, por gerente marcado.
- Precisa estar ligado: `CRM_STAFF_WHATSAPP_ENABLED=true` (o WhatsApp da equipe). Para a
  confirmação ao paciente, a **mensagem ao marcar** em Automação.

## O que não foi feito

- **O envio do modelo à Meta**: o script está pronto (`tools/enviar-modelo-liberacao.py`), mas
  **não foi rodado** — ele precisa ser executado na VPS 2, e a sessão que o escreveu não tinha
  acesso a ela. A aprovação da Meta costuma levar minutos, às vezes horas.
- **Modelo para o desfecho à secretária**: continua mensagem livre (ela recebe sempre no app).
- **Paciente remarcado por liberação**: a mensagem ao marcar não se repete em remarcação — a
  regra de sempre ("uma mensagem ao marcar por horário"). A secretária avisa pela conversa.
- **Teste com o WhatsApp de verdade**: o envio foi provado com o remetente de teste; o fluxo
  ponta a ponta na conta da clínica precisa ser conferido depois de o modelo ser aprovado.
