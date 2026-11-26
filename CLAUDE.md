# CLAUDE.md — SemDor CRM

Guia para quem mantém este repositório (pessoas e agentes). Código, comentários de regra,
documentação e telas em **português (pt-BR)**.

## O que este CRM É — e o que ele NÃO é

**É a mesa de trabalho das secretárias da clínica.** Elas não deveriam ter de alternar entre o
CRM e o sistema Clinica para atender um paciente. Por isso, do mesmo lugar, elas:

- conversam com o paciente pelo WhatsApp e pelo SMS, numa caixa de entrada só;
- **consultam a agenda**, **marcam**, **remarcam** e **cancelam** horários. Tudo passa pela ponte
  do Clinica, com as regras dele, e nunca por uma cópia das regras;
- acompanham a **confirmação** dos horários. O lembrete pergunta se o paciente vem. Quem
  confirmou, quem avisou que não vem e **quem não respondeu** aparecem no sino, no Meu dia e
  no topo da agenda, com a mensagem pronta para a secretária revisar e enviar;
- conferem, na tela **Relacionamento**, quem está em tratamento (BSV, acupuntura e os dois) e
  não vem há 15, 20 ou 30 dias, quem é novo no BSV e quem tem consulta a renovar — listas lidas
  do Clinica, nunca recalculadas aqui — e escrevem a cada um pela conversa.

**NÃO é ferramenta de marketing.** Não há disparo em massa, campanha promocional nem funil de
vendas. Quando alguém pedir uma feature "para divulgar", a resposta é perguntar qual paciente
ela traz de volta e qual ligação ela evita. A direção pediu **coisas simples, mas funcionais**.

## ⛔ UX · DX · CX — toda implementação e toda refatoração respondem às três

A regra é a mesma do repositório Clinica, decidida pela direção. Nenhuma tela, serviço, rota,
migração ou mudança de CI é proposta, documentada ou entregue sem dizer o que faz com:

- 🧑‍💻 **UX** — quem USA: a secretária com o paciente no telefone. O que ela vê, quantos cliques
  dá, quanto espera, o que acontece quando falha e **se ela precisa trocar de sistema**.
- 🛠️ **DX** — quem MANTÉM: quantas peças novas, onde a regra mora (normalmente no Clinica, atrás
  da ponte), como se testa e o que a próxima pessoa precisa saber para não quebrar.
- 🤝 **CX** — a CLÍNICA como cliente: confiança ("parece profissional?"), custo (SMS é cobrado
  por parte, servidor, suporte), risco em produção e o que muda no dia de quem atende.

**Todo `.md` de decisão ou de feature leva as três seções.** Toda proposta com mais de um caminho
traz a **comparação das opções nos três eixos** antes da recomendação. Quando a direção sugere um
caminho e pede para ser refutada, a resposta é essa comparação, com a opção dela, a recomendada e
as melhores que existirem. Nunca é só "concordo, vou fazer".

## ⛔ Regras de tela da recepção (out/2026 — decisão da direção)

A secretária usa o CRM com o paciente no telefone. Toda tela nova ou mexida responde às
regras abaixo, e o PR diz em **UX · DX · CX** como cada uma foi atendida:

1. **Responsivo é requisito, não acabamento.** Toda tela funciona em notebook de 1366 px, em
   monitor largo e no celular (≤ 760 px): nada cortado, nada que role para o lado sem querer,
   botão principal sempre alcançável. A camada visual comum é `wwwroot/design.css` (tokens,
   componentes e movimento — redesenho de out/2026, `docs/crm-redesenho-out2026.md`); o que some ou
   aparece por regra de função continua em `wwwroot/reception.css`. Movimento só pelo `motion.js`,
   que marca o que é novo — animação presa ao CSS piscaria a cada atualização.
2. **Uma porta por pergunta.** Duas telas que levam ao mesmo lugar viram uma. Antes de criar
   menu, aba ou atalho, procure a tela que já responde àquilo; se existir, leve até ela.
3. **Função que saiu, sai inteira.** Quando a direção tira uma função (IA, funil, tarefas,
   fila de ligações, WhatsApp desligado), ela some do menu, da conversa, das configurações e
   dos textos de ajuda. Botão que leva a uma função morta é defeito.
4. **O que pede ação da recepção vira aviso.** Paciente que confirmou, que avisou que não vem
   ou que não respondeu ao lembrete aparece no sino (`/api/notices`, `ReceptionNotices`) — não
   só numa tela que alguém precisa lembrar de abrir. As regras do aviso moram num lugar só.
5. **O telefone não é identidade.** A ficha do paciente da conversa é escolhida e conferida
   pela recepção (nascimento, fim do documento, consulta marcada); o sistema sugere, nunca
   decide sozinho quando há mais de uma ficha.
6. **A ação é escrever, não ligar.** A clínica não usa telefonia pelo CRM: o caminho para
   falar com o paciente é a conversa (abre a que existe ou começa uma por SMS).
7. **Relacionamento é de quem trata**: BSV, acupuntura e os dois — quem só fez consulta não
   entra (a regra mora na ponte, `ClinicRelationshipBridge.Tratamento`).

## Regras que a construção não pode violar

1. **A agenda é do Clinica.** O CRM nunca lê o banco da clínica. Ele chama a ponte
   (`src/Clinica.Crm.Bridge` **no repositório Clinica** — a cópia daqui é histórica, só para
   regressão, e não se publica). Marcar usa `AgendaService.AgendarAsync`; cancelar usa
   `CancelarAsync`, que suspende as guias. Uma regra de agenda reescrita aqui seria uma segunda
   verdade.
2. **O mesmo fato tem a mesma palavra nas duas pontas.** A resposta pelo WhatsApp (CRM) grava o
   mesmo contato e o mesmo vocabulário do balcão (e da resposta pelo antigo link do SMS do Clinica,
   que saiu na fase 3). Na agenda do balcão,
   "não vou" e "quero remarcar" aparecem como **"Não vem — remarcar"**, nunca como "Confirmou".
3. **A mensagem ao paciente diz o que a clínica FEZ.** Ela não anuncia o que ninguém fez. Cancelar
   ou remarcar pela equipe não manda mensagem sozinho: a secretária revisa e envia.
4. **Ação com o paciente pede confirmação explícita e é idempotente.** Reservar, confirmar,
   remarcar e cancelar repetem o mesmo comando quando a resposta se perde. Um segundo clique
   nunca cria um segundo horário nem cancela duas vezes.
5. **SMS custa dinheiro.** O texto vai sem acento (GSM-7), em no máximo 3 partes, e cada aviso sai
   uma vez só. Provedores aceitos: **Zenvia, Twilio ou API própria**. **O CRM é o único que manda
   SMS** (fase 3 Recepção×CRM, out/2026: o lembrete de SMS do Clinica saiu). **Em produção é a Brevo**, pela API própria (`generic`), com os IPs das duas VPS
   liberados lá. **O WhatsApp é só pela API oficial da Meta** (`META_WA_*`). **A Infobip saiu do CRM
   por inteiro** (nov/2026, `docs/crm-infobip-removida.md`): não volte a citá-la em código, tela ou
   texto de ajuda; variável `INFOBIP_*` que sobrar impede a partida.
6. **PARAR vale para os dois canais e para as duas pontas** (revoga a autorização de mensagens
   no Clinica pela ponte), **o recall só convida quem autorizou e está na fila de recall da
   clínica**, e **nada sai sem configuração**: sem a variável, a feature
   fica desligada e tudo funciona como antes.

## Produção

A instalação real (VPS 2 `191.252.92.246`, Caddy, Brevo, o que está ligado, como publicar com
`tools/crm-release.py` e o que ficou para depois) está em **`docs/producao-out2026.md`**. A
metade da clínica (VPS 1, ponte, túnel e os cinco apps) está em
`Clinica/docs/crm-em-producao-out2026.md`.

## Comandos

```text
dotnet build SemDor.Crm.sln -c Debug
dotnet test SemDor.Crm.sln -c Debug
node --test tests/*.test.cjs
node tools/responsivo/agenda-sem-corte.mjs   # depois de npm install --prefix tools/responsivo e playwright install chromium
```

O `global.json` local pode estar marcado como `skip-worktree` para o SDK deste ambiente. **Nunca
o commite.**

## Antes de entregar

- Rode as três redes acima contra a árvore que vai ser commitada.
- Mexeu em contrato com o Clinica (`ClinicContracts.cs`)? O arquivo é **idêntico** nos dois
  repositórios: campo novo entra no fim do record, com valor padrão. Rode também a suíte
  `tests/Clinica.Tests/PonteCrm` do Clinica.
- Mexeu em `/api/*`? A tela nativa do WhatsApp da Recepção (repositório Clinica) consome essa
  API pelo contrato de `docs/api-para-os-apps.md` (`ApiParaOsApps.cs`, idêntico ao
  `ContratosDoCrm.cs` do Clinica, com o teste que trava a forma). Campo que some ou muda de
  nome quebra a Recepção; o teste de contrato é o que acusa antes.
- O documento da feature leva UX · DX · CX e diz o que **não** foi feito, com o motivo.
