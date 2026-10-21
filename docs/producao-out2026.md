# O CRM em produção — instalação, ligação e o que mudou na recepção (out/2026)

Este é o diário do que foi feito entre 17 e 18/10/2026: o CRM saiu da demonstração e passou a
ser a mesa de trabalho das secretárias. A metade da clínica (VPS 1, ponte, túnel e os cinco apps)
está em `Clinica/docs/crm-em-producao-out2026.md`. O roteiro genérico continua em
`Clinica/docs/vps-do-crm.md`.

> **Nenhum segredo aqui.** A chave da ponte, a senha do `.pfx`, a do webhook e a da Brevo só
> existem em `/etc/semdor-crm/` na VPS 2 e nunca foram exibidas.

---

## 1. Onde o CRM roda

| Peça | Valor |
|---|---|
| VPS 2 | Locaweb `vps72441`, IP `191.252.92.246`. SSH **só** como `clinica-admin`, com chave. `root` bloqueado. **fail2ban ativo**: não insista com chave ou usuário errados |
| Serviço | systemd `semdor-crm`, usuário de serviço `semdor-crm` |
| Instalação | `/opt/semdor-crm/installation` (versões em pastas, selecionadas por `crm-release.py`), ferramenta em `/opt/semdor-crm/crm-release.py` |
| Dados | `/var/lib/semdor-crm/data` e `/var/lib/semdor-crm/keys` |
| Configuração | `/etc/semdor-crm/production.env` (root:semdor-crm, 640), `accounts.json`, `chaves.pfx` |
| Backups das seleções | `/var/backups/semdor-crm/selecao-*` (um por publicação) |
| Caddy | `crm.clinicasemdormacae.com.br` → `127.0.0.1:8080` (tela); `avisos.clinicasemdormacae.com.br` → `127.0.0.1:8081` (webhooks e mídia). Certificado Let's Encrypt automático |
| DNS | Cloudflare, registros A **em "DNS only"** (com o proxy laranja o certificado não sai) |
| Agenda | Ponte do Clinica em `http://10.8.0.1:5190`, pelo túnel WireGuard (a VPS 2 é `10.8.0.2`) |
| Login | As secretárias entram com o **usuário e a senha do sistema da clínica** (pela ponte) |

## 2. O SMS: Brevo

- Ligado como provedor `generic` (`CRM_SMS_PROVIDER=generic` + endpoint da Brevo). A chave
  da Brevo foi colada direto de uma VPS para a outra, sem passar pela tela.
- A Brevo **exige liberar o IP** de quem chama. Os dois IPs estão liberados: `191.252.92.246`
  (CRM) e `177.153.66.251` (lembrete da ponte). Sem isso a Brevo devolve 401
  "unrecognised IP".
- Evento "rejected" na Brevo costuma ser **falta de crédito**.
- O iPhone filtra SMS que parece promoção. As medidas adotadas foram texto transacional,
  dizendo o que a clínica fez, e pedir ao paciente para responder ou salvar o contato.
- O texto vai **sem acento**: com acento, cada parte cabe 70 caracteres em vez de 160.

## 3. O que está ligado

`CRM_BOOKING_ENABLED`, `CRM_SCHEDULING_ENABLED` e `CRM_SEND_ENABLED` estão `true`, aprovados
pela direção depois do SMS de teste chegar ao celular da equipe. Continuam **desligados** o
lembrete automático, o recall automático, a IA e o despacho clínico. **O CRM não manda nada
sozinho a um paciente.**

## 4. O desenvolvimento (PRs deste repositório)

| PR | O que entregou |
|---|---|
| **#5** | O CRM entra com o login e a senha do sistema da clínica |
| **#6** | Recepção simples: menu enxuto, agenda por dia (com situação em português), recall **sem a trava de LGPD** e telefone sempre com o 55 (`Store.BrazilianPhone`) |
| **#7** | **Paciente da conversa**: "É este paciente / Identificar / Trocar", buscando a ficha pela ponte (`PatientIdentity`, `/api/conversations/{id}/patients` e `/patient`), porque o telefone não é identidade. **Avisos da agenda** no sino e no Meu dia: não vem, sem resposta e confirmou (`ReceptionNotices`, `/api/notices`, `reception.js`). **Relacionamento** só com BSV e acupuntura, com "Enviar mensagem" no lugar de "Ligar". **Configurações** sem as sobras de funções retiradas. **Barra lateral** agrupada (Atendimento / Pacientes / Gestão) e o CRM **responsivo**: 72 px de ícones abaixo de 1100 px e navegação embaixo até 760 px, conferido em 375 a 1920 px. **Mensagem pronta** por aviso. **Agenda do dia com a resposta ao lembrete**: selo na linha, resumo por dia, pílulas que filtram e "Enviar mensagem" |

Saíram inteiras, a pedido da direção: IA/treinamento, funil, tarefas, "Retornos e
recuperação" (a fila de ligações) e o botão Ligar.

### As palavras e as regras que ficaram num lugar só

- Resposta ao lembrete na linha da agenda: **"Confirmou"**, **"Não vem — remarcar"** e
  **"Não confirmou"**, as mesmas palavras da agenda do balcão do Clinica (`reception.js`,
  `rowAnswer`/`rowLabel`).
- Aviso "sem resposta": o lembrete saiu há pelo menos 3 h, e o horário cai até o **fim do
  próximo dia útil**, ou em 36 h se isso for mais longe (`ReceptionNotices.HorizonEnd`). A
  regra é a mesma do Clinica: na sexta já aparece quem não respondeu para a segunda.
- A mensagem pronta é **rascunho**: entra no campo de resposta, sem acento, e a secretária envia.

## 5. Como publicar de novo

Na máquina de desenvolvimento, a partir da `main`:

```text
dotnet publish src/Clinica.Crm/Clinica.Crm.csproj -c Release -p:UseAppHost=false -p:IsTransformWebConfigDisabled=true -p:DebugType=None -p:DebugSymbols=false -o <pasta>\pub
python tools/crm-release.py pack --published <pasta>\pub --destination <pasta>\pacote --commit <commit>
```

O `pack` imprime o `releaseId` e o `manifestSha256`. Copie o pacote para a VPS 2 e lá:

```text
crm-release.py verify  --package P --manifest-sha256 H
systemctl stop semdor-crm                      # o stage recusa "Instalação em uso"
sudo -u semdor-crm crm-release.py stage  --package P --installation /opt/semdor-crm/installation --manifest-sha256 H
sudo -u semdor-crm crm-release.py select --installation /opt/semdor-crm/installation --configuration /etc/semdor-crm/production.env --release-id ID --backup-destination /var/backups/semdor-crm/selecao-<data>
systemctl start semdor-crm
```

Confira em `https://crm.clinicasemdormacae.com.br/health/ready`, que deve responder `ready`,
e pela versão dos arquivos no `index.html` (`?v=`). Para voltar atrás, rode `select` com o
`releaseId` anterior. **Teste sempre pela URL pública**: direto na 8080, sem os cabeçalhos do
Caddy, a resposta é 400.

Em produção hoje (21/10, 15:30): `79f823e9e450-bcfbcbb151d7` — na conversa saíram o Concluir e o menu ⋯ (fica Transferir; Canais na ficha) e Configurações usa abas no topo em todas as seções (PR #26); anterior `13c8338d48ea-03e2db937caf` (PR #25, 11:51), backup em `/var/backups/semdor-crm/selecao-20261021-79f823e`. Antes disso (21/10, 09:22): `c63eb39d4d88-e37ac255cb52` — o número é conferido antes do WhatsApp (fixo e número já recusado pela Meta não recebem o modelo), o envio à Meta repete sozinho quando não saiu por DNS/conexão, os avisos não falam mais em Infobip e o pedido de cancelamento tem resposta própria (PR #23); backup em `/var/backups/semdor-crm/selecao-20261021-c63eb39-b`. **O pacote foi montado no PC** (o GitHub Actions estava bloqueado por pagamento), pelos comandos acima, a partir do commit `c63eb39`. ⚠️ O `/health/ready` responde **JSON** (`{"status":"ready"}`), não o texto `ready`: roteiro que compara o texto puro dá a versão por quebrada e volta atrás sem motivo (aconteceu nesta publicação, por ~20 s).

**DNS da VPS 2 (21/10):** os DNS da Locaweb (`186.202.26.26`/`27.27`) falharam das 07:30 às 07:34 e três respostas automáticas ficaram sem confirmação. Entrou DNS reserva em `/etc/systemd/resolved.conf.d/semdor-dns-reserva.conf` (`DNS=1.1.1.1 8.8.8.8`). A Locaweb bloqueia UDP/53 para fora; o resolved cai para TCP sozinho. Para desfazer: apagar o arquivo e `systemctl restart systemd-resolved`.

Antes dela (20/10, à noite): `29d498b144b6-5f0683e2f0fe` — só modelos aprovados pela Meta, escrever reabre a conversa (sem "Reabrir") e 6 modelos de utilidade enviados à Meta; backup em `/var/backups/semdor-crm/selecao-20261021-29d498b`. Antes dela: `b0f77a5eda9c-9086869ecf2b` — a main com o menu dos 4 setores, as regras de
assumir/transferir/retorno e as Configurações enxutas, sem o expediente (`docs/crm-setores-e-regras.md`). Backup da
seleção em `/var/backups/semdor-crm/selecao-20261021-b0f77a5`. A anterior era `3f28f2de9104-c5eccbf2902e`
(antes: `ff30097fe944-dad333b5b096`, com o redesenho da central). **Menu de boas-vindas ligado**: Rayssa responde pela Clínica SemDor (dor/BSV); Flávia pela acupuntura,
Mater Yang e Outras especialidades; uma cobre a outra. O número é novo: só o CRM responde nele.
Os cinco modelos da Meta estão **aprovados** (o `semdor_iniciar_atendimento`, de utilidade, está em análise desde 20/10); o pedido de confirmação das 06:00 liga em
Configurações → Automação → Agenda e lembretes, com o modelo `semdor_lembrete_sessao`.

Na VPS 2 o `sudo` sem senha do `clinica-admin` vem do `90-cloud-init-users`, criado pela
Locaweb na criação da máquina; não há arquivo da instalação ali. A permissão temporária da
instalação era na VPS 1 e foi removida em 18/10. Os arquivos temporários do `/tmp` das duas
foram apagados.

## 6. 🧑‍💻 UX · 🛠️ DX · 🤝 CX

- 🧑‍💻 **UX**:
  - A secretária abre o CRM e vê no sino, no Meu dia e no topo da agenda de quem correr atrás.
  - Escreve pela conversa, com a mensagem já redigida.
  - Confere quem é o paciente antes de agir.
  - Funciona no notebook, no monitor largo e no celular.
- 🛠️ **DX**:
  - A agenda e as regras continuam no Clinica, atrás da ponte.
  - O aviso tem uma regra só (`ReceptionNotices`) e o selo uma função só (`reception.js`), com
    testes C# e `node --test`.
  - A publicação é versionada e reversível.
- 🤝 **CX**:
  - Uma tela profissional e enxuta, sem funções mortas.
  - O SMS é cobrado por parte, por isso vai sem acento e só quando a secretária manda.
  - Os dados ficam no Brasil.

## 7. O que ficou para depois

- **Resposta do paciente por SMS dentro da conversa**: falta o adaptador do webhook da Brevo
  em `avisos.`.
- **Respostas salvas com variáveis** e **concluir a conversa com o desfecho**.
- **Horário de silêncio do SMS**.
- **Cópia do `chaves.pfx`** fora da VPS 2.
- `crm-release.py` ainda exige `CRM_AGENTS_FILE` com o login da clínica ligado.
