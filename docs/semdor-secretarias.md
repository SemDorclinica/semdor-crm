# O @SemDor das secretárias (out/2026)

A IA da Anthropic (o mesmo `SemDorIA` da fase 2, `docs/semdor-ia.md`) passa a ajudar a secretária na
mesa de trabalho, sem trocar de tela. Ela **lê e redige**; quem decide e quem envia é a secretária
(regra 3 do CRM: a mensagem ao paciente diz o que a clínica FEZ, e a secretária revisa e envia).

## O que a secretária vê

Tudo o que a tabela mostra vale **também na tela de WhatsApp dos apps** (a Recepção nativa, desde 24/10:
✨ no campo, ↶ depois da revisão, "✨ Resumo" no cabeçalho, as etiquetas na lista e o aviso da gestão no topo
da lista) — pelas mesmas rotas, com a sessão do bilhete (`docs/api-para-os-apps.md` §9). Só o sino é o de cada
lado: o do CRM web toca aqui; o dos apps é o da Recepção, que ainda não recebe a etiqueta de atenção.

| Onde | O quê | Como funciona |
|---|---|---|
| Campo de resposta, ao lado do anexo | **✨** | Campo **vazio**: o @SemDor lê a conversa e escreve uma sugestão no campo. Campo **com texto**: ele corrige ortografia e tom, sem mudar o sentido, e o **↶** volta ao texto dela. Nada é enviado. |
| Cabeçalho da conversa | **✨ Resumo** | Três linhas: o que o paciente quer, o que já foi feito, o que falta. Para quem assume uma conversa longa ou volta do almoço. |
| Fila de conversas | **✨ Remarcar**, **✨ Dúvida**, **✨ Documento**… | O assunto da mensagem nova de quem espera a clínica. Em vermelho quando pede atenção já (relato de sintoma grave, reação ao tratamento, reclamação). Some quando a clínica responde. |
| **Sino** | **Atenção** | A mensagem que o @SemDor leu como sintoma grave, reação ao tratamento ou reclamação, ainda sem resposta, toca o sino, na aba "Pedem ação", antes dos avisos da agenda. "Escrever" abre a conversa. Sai quando a clínica responde (regra 4 do CRM; a regra mora em `ReceptionNotices.DoSemDor`). |
| Topo da tela (só gestão) | Aviso | Quando a IA está ligada e parou de responder, diz o porquê em uma frase (ex.: falta o workspace da chave, conta sem crédito). |

## Regras que a construção garante

- **O mínimo vai à Anthropic** (`ConversaParaIA`): as últimas 16 falas, cada uma com até 600
  caracteres, e só o **primeiro nome**. Oito dígitos ou mais (CPF, RG, cartão, telefone com DDD)
  viram `[número]`; e-mail vira `[e-mail]`. Hora, data e número curto ficam. Anexo vira marcador
  (`[áudio]`, `[arquivo]`), nunca o conteúdo. **As notas internas da equipe não vão.** Ficha,
  prontuário, convênio e agenda não vão.
- **A instrução proíbe inventar** horário, valor, convênio, endereço, profissional, preparo ou
  orientação de saúde. Quando a resposta depende disso, a sugestão diz que vai verificar. Ela
  nunca diz que marcou, remarcou, confirmou ou cancelou, e orienta o pronto-socorro em relato grave.
- **A etiqueta da fila fica fora da conversa** (tabela `workspace`, tipo `semdor-triagem`):
  guardá-la não muda a versão (a secretária no meio de uma resposta não recebe "a conversa
  mudou") nem a ordem da fila. Cada mensagem é lida uma vez; no máximo 10 por rodada de 20 s; só
  conversas abertas, esperando a clínica, com texto do paciente das últimas 48 h.
- **Liga e desliga com a IA** (`CRM_SEMDOR_AI_ENABLED` + `ANTHROPIC_API_KEY`). Desligada, os
  botões e as etiquetas somem e tudo é como antes. Falhando, a secretária recebe "o @SemDor não
  respondeu agora" e escreve normalmente.
- **Chave de organização**: a chave da clínica não é presa a um workspace, e a Anthropic recusa a
  chamada sem o cabeçalho `anthropic-workspace-id` (visto ao ligar em 22/10/2026).
  `CRM_ANTHROPIC_WORKSPACE_ID` o envia em toda chamada (`SemDorIA.ClienteHttp`).

## Como ligar

Em `/etc/semdor-crm/production.env`: `CRM_SEMDOR_AI_ENABLED=true`, `ANTHROPIC_API_KEY` e
`CRM_ANTHROPIC_WORKSPACE_ID` (no Console da Anthropic, em Settings → Workspaces). Reiniciar o CRM.

## O que NÃO foi feito

- **A chamada real não foi testada no desenvolvimento** (a chave fica só na VPS 2). Os testes usam
  uma IA falsa; a demonstração (`CRM_DEMO`) usa respostas fixas (`SemDorSecretariaDemo`). O
  primeiro uso real é em produção; falhando, o aviso da gestão diz o motivo.
- **A IA não roda nos apps do Clinica**: a chave fica num servidor só. A tela de WhatsApp dos apps chama
  as rotas deste CRM (24/10); o chat da equipe dos apps continua com as regras.
- **Não há envio automático nem resposta automática ao paciente.** É de propósito (regra 3).
- O contrato com a Anthropic (DPA) e a base legal do art. 33 continuam pendentes
  (`Clinica/docs/conformidade-lgpd.md`, item 10).

## 🧑‍💻 UX

Um toque escreve a primeira versão da resposta, ou acerta o texto que a secretária digitou com
pressa; ela revisa e envia. O resumo poupa ler a conversa inteira. A fila mostra de cara quem quer
remarcar, quem pediu documento e quem precisa de atenção já. Os botões têm o tamanho do anexo e do
áudio (o campo é estreito com a ficha aberta), com o nome completo na dica e para leitor de tela;
o "Escrevendo…" é um ponto que pulsa (parado com movimento reduzido).

## 🛠️ DX

`SemDorSecretaria.cs` (o que vai ao modelo, a interface, a demonstração, a etiqueta e a rotina),
`SemDorIA.Secretaria.cs` (as instruções e as três chamadas sobre o mesmo cliente),
`wwwroot/semdor-secretaria.js|css` (montado pelo `app.js` como os outros módulos). Rotas:
`POST /api/conversations/{id}/semdor/sugestao`, `.../semdor/resumo`, `GET /api/semdor/estado`; a
lista de conversas ganhou `semdor`. Testes: `SemDorSecretariaTests` (máscara, primeiro nome,
notas fora, workspace, motivo sem a chave, fila lida uma vez e sem mudar a versão).

## 🤝 CX

A recepção responde mais rápido e com o mesmo tom, sem sistema novo. Custo: uma chamada curta por
mensagem nova de paciente (a etiqueta) e por toque no ✨ ou no Resumo — centavos por dia no volume
da clínica. Risco contido: nada sai sem a secretária, a IA não vê a ficha, e desligar é uma variável.
