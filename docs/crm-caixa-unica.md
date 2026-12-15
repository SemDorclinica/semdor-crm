# Caixa única do WhatsApp (dez/2026)

Pedido da direção, com a proposta "Conversas do WhatsApp" aprovada pelo Design SemDor. A secretária
disse que estava perdida: não sabia quem já tinha sido atendido. **Uma secretária só** atende o
WhatsApp, então a distribuição por pessoa saiu e a lista virou uma caixa só, como no próprio WhatsApp.

## O que mudou

- **A saudação continua igual.** O texto e as 4 opções (Clínica SemDor, SemDor Acupuntura, Clínica
  Mater Yang, Outras especialidades) não mudaram.
- **A escolha do paciente vira filtro, não pessoa.** A opção grava a etiqueta `setor-<opção>`
  (`Store.IdDaEtiquetaDoSetor`), a especialidade e o grupo, como antes. Ninguém recebe a conversa:
  ela fica sem responsável, na lista de quem atende.
- **Sem distribuição automática.** Saíram:
  - a volta do `ReceptionFlowWorker` que entregava conversas (`AssignPendingSpecialtyConversations`);
  - o `SpecialtyAssignment.cs` e os testes dele;
  - as regras de setor (tempo do setor, setor padrão, retorno à mesma pessoa), com a rota
    `/api/reception/rules` e o `rules` do `/api/clinic`;
  - a trava que impedia escrever fora do tempo do setor. Escrever nunca é barrado.
- **Paciente que volta depois de resolvida** (`ReceptionSectors.ReturnToSector`, prazo `PrazoDoRetorno`):
  - **em até 24 h:** a conversa reabre na mesma opção, sem repetir a saudação, com a trilha
    "Paciente voltou em até 24 h: seguiu em X sem a saudação";
  - **depois de 24 h:** sai a etiqueta da opção antiga (`LimparOpcao`; as etiquetas manuais ficam),
    a saudação sai de novo e o paciente escolhe de novo.
- **Transferir para um setor** (web) põe a conversa no filtro dele, sem responsável, e não pede aceite.
- **A prévia da lista** (`VitrineDaLista`) passa por cima da mensagem automática que veio depois do
  paciente. Assim a linha mostra o que o paciente escreveu e a seta "in", e a tela sabe que ele
  espera resposta. A mensagem automática não conta como resposta da recepção.
- **Configurações → Atendimento:** cada opção só diz em que filtro aparece. Saíram responsável,
  cobertura, o aviso "sem cobertura" e o cartão Regras. O botão "Usar as 4 opções da SemDor"
  preenche as 4 opções na ordem da saudação.
- **Equipe:** o cartão da pessoa não mostra mais setor nem cobertura.

## Contrato com os apps (`ApiParaOsApps.cs` ≡ `ContratosDoCrm.cs`)

- `AppGreeting` ganhou `Options` no fim, com valor padrão `null`.
- O record novo `AppGreetingOption(Label, LabelId)`, também no fim do arquivo, traz o nome da opção
  e a etiqueta que a escolha grava. Com ele, a Recepção monta os chips com o rótulo completo.
- Nada saiu nem mudou de nome. SHA-256 novo: `31331f2b0084bdf5f68cfa649eabebc1e7f7f6d92acfafdb05cda0c76f7df34f`.

## 🧑‍💻 UX

- A secretária vê uma lista só, com **Todas · Não lidas** e um chip por opção da saudação. A tela é a
  da Recepção (repositório Clinica).
- A linha diz o que a conversa precisa: o paciente escreveu por último ou já foi respondido.
- Ninguém some da lista dela porque "era de outra pessoa", e ninguém fica preso numa fila por
  10 minutos.
- A configuração ficou com duas perguntas por opção: o nome e a descrição.

## 🛠️ DX

- Menos peças: −1 arquivo de distribuição e −1 laço no trabalhador.
- As regras de setor saíram da `Store`, do `Program.cs` e da tela.
- O retorno em 24 h mora num método só (`ReturnToSector`), com o prazo numa constante.
- A prévia da lista mora em `VitrineDaLista`, com testes.
- Testes: `SectorRulesTests` (escolha, retorno em até 24 h e depois disso, transferência, escrever
  nunca barrado), `VitrineDaListaTests`, `ApiParaOsAppsTests.Saudacao_traz_as_opcoes_…` e os testes
  JS de configurações, transferência e equipe.
- Os campos `MenuOption.AgentId` e `CoverAgentIds` continuam no modelo salvo para ler configurações
  antigas, mas a tela grava os dois vazios.

## 🤝 CX

- Sem custo novo: nenhuma mensagem nova ao paciente, e a saudação é a mesma.
- O servidor faz menos trabalho: a varredura de distribuição a cada 500 ms saiu (ver
  `varredura-de-setor-leve.md`).
- Risco: conversas que hoje têm responsável continuam com ele até alguém resolver ou transferir.
  Nada é desatribuído à força na publicação.

## O que NÃO foi feito, e por quê

- **Limite de atendimentos e o "Assumir" na web:** continuam no CRM web, para a gestão. A Recepção
  nativa não usa mais esses botões.
- **"Falar com &lt;responsável&gt;" da retenção:** continua, porque é outro fluxo, o de quem pede
  para cancelar.
- **Conversa encerrada por inatividade:** sai de "Todas" como uma resolvida e aparece na busca.
  A regra de inatividade não mudou.
- **Apagar `AgentId`/`CoverAgentIds` do modelo:** não foi feito, porque configurações salvas antigas
  ainda trazem os dois campos.
- **Regras de distribuição da área de trabalho (`WorkspaceStore.SaveRule`, "balanced"/"agent"):**
  continuam no código da gestão web. Com uma regra dessas salva e alguém conectado, a conversa que
  chega ainda pode ganhar um responsável. Na Recepção nativa isso não aparece mais. Não há tela
  para essas regras (só a rota `POST /api/routing-rules`): antes de publicar, confira se a base de
  produção tem alguma salva.
