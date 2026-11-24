# O CRM mais perto do WhatsApp: o que chega e o histórico (24/11/2026)

O dono pediu: "figurinhas, animações enviadas, correção do tempo e histórico das conversas/respostas… o CRM está CRU". Depois acrescentou: "ordem cronológica certinha de cada mensagem, tanto mensagens, notas, bugs e afins".

A foto do perfil do paciente não existe na API oficial da Meta. O resto, sim.

## O que foi medido em produção (só leitura, 24/11)

| | Antes |
|---|---|
| Conversas / mensagens | 1.553 / 32.961 |
| Conversas com mensagem fora da ordem de `At` | **127** (231 inversões) |
| Mensagens com citação (`ReplyToId`) | **1** |
| Figurinhas marcadas | 2 |
| Mensagens importadas do celular | 29.552: 23.884 de texto; 4.548 de tipo não mostrado; 1.120 "mídia pelo celular" |
| Mídias do histórico baixadas | **0** |

## As causas e o que mudou

### 1. A ordem e "a correção do tempo": o relógio do servidor estava 37 s atrasado

- 229 das 231 inversões tinham o mesmo desenho: o paciente escreve e a resposta da clínica, gravada **depois**, aparece com hora **anterior** (mediana de 32 s, máximo de 35 s).
- A causa: a VPS 2 estava com o relógio **37 s atrasado** (`System clock synchronized: no`). A Locaweb bloqueia o NTP (UDP 123): nenhum servidor NTP responde.
- A hora da mensagem que chega é da Meta; a da que sai é do servidor. Com o relógio atrasado, as duas não batem.

**Feito:**

- **O relógio.** O `htpdate` (pacote do Ubuntu) acerta a hora pelo cabeçalho `Date` de sites HTTPS: `/etc/default/htpdate` com Google, Cloudflare, Microsoft e registro.br. A diferença caiu de 37 s para menos de 1 s.
- **Uma regra só para a ordem** (`OrdemDaConversa.Ordenar`): as mensagens ficam em ordem de `At`, de forma estável, na gravação (`Store.Save`) e na leitura (`Store.Read`). A mensagem que chega atrasada (webhook repetido, eco do celular, histórico) cai no lugar da hora dela.
- **O que já estava gravado** (`OrdemDaConversa.Corrigir`, na partida, depois do backup da publicação):
  - a mensagem da clínica com hora anterior à que a precede passa a 1 ms depois dela, **sem trocar quem veio antes de quem**;
  - ordenar o antigo só pelo `At` poria a resposta da clínica antes da pergunta do paciente;
  - não mexe em `Version` nem em `UpdatedAt` (a caixa de entrada não embaralha);
  - é idempotente.

### 2. A linha do tempo única (mensagens, notas e eventos)

- `Conversation.Timeline` / `AppConversation.Timeline` (`AppTimelineItem[]`, no fim do record): mensagens, notas internas e eventos da trilha numa ordem só, a do horário real do fato em UTC.
  - Mensagem que veio do WhatsApp: a hora da Meta.
  - Nota e evento: a hora da gravação.
  - Mensagem enviada: a hora do envio (o recibo "entregue/lido" não muda o `At`).
- **Desempate estável:** primeiro a mensagem, depois a nota, depois o evento; dentro de cada um, a ordem de gravação.
- A lista é calculada a cada leitura e não vai ao banco (`Store.ArmazenamentoJson`): uma cópia gravada seria uma segunda verdade.

### 3. Citação (resposta a uma mensagem)

- O `context.id` (o wamid da citada) de cada mensagem recebida vira `ReplyToId`, já traduzido para o Id da mensagem **nesta** conversa (`OrdemDaConversa.Citacao`). A recebida já é o wamid; a enviada o guarda em `ProviderId`.
- Vale também para o eco do celular e para o histórico, quando a Meta mandar.
- Mensagem encaminhada não é citação.

### 4. Figurinha e animação

- A figurinha continua `IMAGE` + `Sticker`, para o app antigo continuar mostrando. A marca agora também chega pelo histórico do celular.
- **Novo `Animated`** (`Message`/`AppMessage`, no fim do record): figurinha animada ou GIF. A tela toca em laço, mudo e sem controles. É lido da marca `animated` da Meta, quando ela vem.

### 5. Mídia do histórico: não há o que baixar

- A doc da coexistência diz que a Meta só manda o id da mídia das mensagens dos **14 dias antes do cadastro**, num webhook à parte.
- O histórico importado vai de 21/07 a 13/10/2026, e o cadastro foi em novembro. Nenhuma mídia estava na janela, então `MidiasGuardadas=0` está **certo**.
- Mesmo que estivesse, o id de mídia que chega por webhook vale 7 dias.
- As 1.120 mensagens "📎 Mídia enviada pelo celular" ficam como estão. O arquivo só existe no celular da clínica.

### 6. A tela do CRM web (e do celular), igual à aba WhatsApp do Clinica

- A conversa segue a `timeline`, com o evento da trilha como uma linha discreta.
- A hora é de America/Sao_Paulo, com separadores Hoje / Ontem / dia da semana / data.
- Abre nas 60 mais recentes e carrega as anteriores ao rolar para cima, sem pular (`wwwroot/linha-do-tempo.js`, com teste node).
- A figurinha aparece sem balão (120–160 px).
- O GIF toca em laço, mudo e sem controles, com o selo "GIF".
- A citação aparece dentro do balão; clicar nela rola até a original e a destaca.
- A prévia da lista diz "Figurinha" ou "GIF".
- A **mídia que não existe mais** (histórico de antes da integração) faz a rota responder **410**, e a tela mostra "Foto não disponível (anterior à integração)". O 404/502 continua sendo "o WhatsApp não entregou" uma mídia recente.
- A rota de mídia passou a servir também a mídia mandada pelo celular da clínica (eco e histórico).
- Fotos em 1366 e 390 px (dados fictícios): `Shared/Clinica/crm-ux/fotos-crm-web-mais-whatsapp/`.
- **Sem azul-marinho em tela nenhuma** (regra do dono): o aviso (toast) passou a fundo branco com borda de ação `#1E62AC`; o dia escolhido da semana na agenda e o filtro ativo usam a cor de ação. O ícone ativo do menu, o avatar e o `--brand` da recepção trocaram o antigo `#284B9E` por `#1E62AC`.
- O selo "Importada do celular" fica numa linha própria, com folga de 8 px sobre a hora.

## 🧑‍💻 UX

- A conversa lê na ordem em que aconteceu, inclusive com nota e evento no meio.
- A resposta do paciente mostra o que ele citou.
- A figurinha aparece sem balão, e a animada toca sozinha (quando a tela ligar os campos; quem desenha é o Design SemDor).
- A hora das mensagens da clínica passa a bater com a do celular.

## 🛠️ DX

- A regra da ordem e da linha do tempo mora num arquivo só (`OrdemDaConversa.cs`), com teste (`MaisPertoDoWhatsAppTests`).
- O contrato ganhou dois campos no fim (`AppMessage.Animated`, `AppConversation.Timeline` + `AppTimelineItem`). O Clinica recebe o mesmo arquivo, com o mesmo hash.
- **Para a próxima pessoa:** o relógio da VPS 2 depende do `htpdate`. Se voltar a atrasar, `systemctl status htpdate` e `timedatectl`. Não adianta mexer no `timesyncd`: o UDP 123 está bloqueado.

## 🤝 CX

- A clínica passa a ver a conversa como no celular, sem resposta antes da pergunta. Isso pesa na confiança no CRM.
- Risco baixo:
  - a correção do que já estava gravado roda depois do backup da publicação, é idempotente e só mexe no `At` das mensagens que estavam com hora errada;
  - o `htpdate` é um pacote do Ubuntu e sai com `apt remove`.

## O que não foi feito (e por quê)

- **As citações e os tipos do histórico importado não voltam.** O corpo bruto do histórico não é guardado depois de importado (`history_inbox` vazia, também nos backups). As 4.548 mensagens "de tipo que o CRM ainda não mostra" e as citações do histórico ficam como estão.
- **As citações das mensagens ao vivo de antes de hoje não voltam:** o `context.id` nunca foi gravado. A única antiga é a que já existia.
- **GIF:** a doc da Meta não documenta uma marca para GIF recebido. O CRM lê `animated` onde vier; se a Meta não marcar, o GIF chega como vídeo comum.
- **Foto do perfil:** não existe na API oficial.
- **A VPS 1** (ponte e apps) provavelmente tem o mesmo bloqueio de NTP. Não foi conferida nem mexida.
