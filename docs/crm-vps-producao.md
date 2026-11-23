# O CRM em produção numa VPS própria, só com SMS (out/2026)

> Decisão da direção: o CRM fica **na web**, numa **VPS separada no Brasil**, ligado à ponte
> da clínica por um **túnel WireGuard**. O lembrete de SMS sai com as máquinas da clínica
> desligadas. O **WhatsApp fica para outro momento**.

O roteiro completo, comando por comando, para as duas máquinas, está no repositório
**Clinica**, em `docs/vps-do-crm.md`: a ponte é de lá e o lembrete de SMS roda nela. Este
documento diz o que mudou **no CRM** e onde estão os arquivos da VPS 2.

## 1. O que mudou no CRM

| Peça | O que faz |
|---|---|
| `Settings.Read` | **WhatsApp desligado** quando não há NENHUMA variável `META_WA_*`. Basta uma preenchida para o canal ser tratado como ligado e todas passarem a ser exigidas. Sem WhatsApp e sem SMS, a central não sobe. |
| `Settings.SendRestriction` | com o WhatsApp desligado, envio por WhatsApp é recusado com a frase "fale por SMS ou por telefone"; o SMS passa |
| Tela "Conexões" e saúde da operação | dizem "WhatsApp desligado nesta instalação" em vez de mostrar um número que não existe |
| `ClinicConnector` | aceita `http://` para a ponte quando o endereço é de **rede privada** (o IP do túnel); nome de máquina e IP público continuam exigindo `https://` |
| `tools/crm-contas.py` | cria a conta de cada secretária com o hash que o login confere; a primeira conta é a administradora |
| `deploy/vps/` | serviço, configuração de exemplo, Caddy, WireGuard e backup diário |

## 2. Opções consideradas

A comparação completa (mesma VPS com porta aberta, mesma VPS com Cloudflare Tunnel e VPS
separada) está no `docs/vps-do-crm.md` do Clinica. A decisão foi a VPS separada: o servidor
exposto à internet nunca é a máquina do banco de saúde.

| Para o WhatsApp desligado | 🧑‍💻 UX | 🛠️ DX | 🤝 CX |
|---|---|---|---|
| Exigir um provedor de WhatsApp mesmo sem usar | a instalação não sobe | nada novo | contrato com um fornecedor que a clínica recusou |
| Um interruptor `CRM_WHATSAPP_ENABLED` | igual | mais uma variável que pode contradizer as outras | igual |
| **Ausência das três variáveis = desligado** (escolhida) | a tela diz que está desligado | uma regra; configuração pela metade continua sendo erro | ligar depois é só preencher as três |

## 3. UX · DX · CX

- 🧑‍💻 **UX** — a secretária entra em `crm.SEU-DOMINIO` com o login dela. As conversas por SMS,
  a agenda, o Relacionamento e os Retornos funcionam. Onde haveria WhatsApp, a tela diz que
  ele está desligado.
- 🛠️ **DX** — nenhuma regra de agenda nova no CRM. A instalação passa pelo `crm-release.py`
  de sempre. Os testes `SmsOnlyInstallationTests`, `SmsOnlyHttpTests` e `AccountsToolTests`
  cobrem as recusas, a subida HTTP em produção e o hash das contas.
- 🤝 **CX** — sem contrato de WhatsApp agora. O CRM, exposto à internet, não tem a senha do
  banco da clínica. Nada envia antes de `CRM_SEND_ENABLED=true`.

## 4. O que NÃO foi feito, e por quê

- **WhatsApp** — decisão da direção. Entrou depois, pela API oficial da Meta (`META_WA_*`,
  `docs/crm-whatsapp-meta.md`).
- **Lembrete de confirmação pelo CRM** — o lembrete de 24h é do **Clinica** (a ponte roda o
  `LembreteSmsService`). Um segundo lembrete aqui mandaria dois SMS para a mesma sessão.
- **Os scripts antigos de `deploy/crm/`** (`install-private-bridge.py` e companhia) estão
  presos a uma versão específica (hash e migration fixos) e ao desenho de uma máquina só.
  Ficam como histórico; o serviço novo da ponte é o do Clinica (`deploy/ponte-crm/`).
