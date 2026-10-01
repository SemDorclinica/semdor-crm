# Interface e navegação da central

Entrega de 30/09/2026. O logo oficial foi preservado. A mudança reorganiza a interface do CRM existente e mantém os fluxos de atendimento, agenda, notas, transferência, tarefas e permissões.

## Navegação

- Barra superior de uma linha no desktop: Atendimentos, CRM e Gestão.
- Menu CRM: Meu dia, Agenda, Contatos, Recall, Tarefas, Funil e Envios do Clínico.
- Menu Gestão: Visão geral, Operação, Relatórios, IA e treinamento e Auditoria. As regras de acesso existentes continuam valendo.
- Acessos diretos a Canais e Configurações. Canais usa a seção existente de configurações e conserva o endereço `#settings/connections`.
- Busca global, atenção do operador, disponibilidade e conta permanecem no cabeçalho.
- O menu fecha ao escolher uma página, clicar fora ou pressionar Escape. A página selecionada mantém `aria-current`.

## Caixa de entrada

O atendimento está dividido em lista de conversas, histórico/composição e ficha do paciente. A lista tem um único cabeçalho, abas de situação, busca e filtro rápido de não lidas. O botão de arquivo abre Encerrados e mantém nome acessível e tooltip. Os filtros operacionais, a ordenação, os indicadores de espera e Próximo da fila ficam em um painel, com contador e resumo dos filtros aplicados.

As linhas dão prioridade ao nome, às etiquetas de especialidade e do contato, à prévia da mensagem e à fila. Etiquetas repetidas são deduplicadas; etiquetas excedentes ficam disponíveis pelo indicador +N e na ficha. Cada conversa mantém o indicador de WhatsApp, horário relativo com data completa no tooltip e contador de mensagens não lidas. Avatares usam iniciais reais; nenhuma foto de paciente foi copiada da referência. Retornos vencidos, espera acima de 15 minutos em expediente e falhas de envio continuam destacados.

As ações principais continuam junto à conversa. Acompanhamento, lembrete, filtro do histórico, medição de espera e auditoria ficam em “Mais ações do atendimento”. O estado do acompanhamento continua visível e abre esse menu. Presença de outros operadores e transferências pendentes permanecem visíveis. Modelos WhatsApp e oferta de atendimento humano ficam em “Mais ações” no compositor. Os identificadores e eventos existentes foram conservados. Rascunhos continuam vinculados à conversa.

Em telas a partir de 1400 px, a ficha aparece ao lado da conversa. Nas demais, abre como painel. No celular, lista e conversa ocupam a tela em momentos diferentes, com botão para voltar. A barra superior usa duas linhas; menus e filtros se abrem dentro da tela, inclusive a 320 px.

## Base visual

Os encaminhamentos usam especialidade, responsável preferencial opcional e
atendentes de cobertura. Filtros e seletores de filas saem das telas de atendimento,
transferência, equipe e relatórios. A lista mostra o responsável, e o cabeçalho
da conversa mostra a especialidade ou serviço. O painel agrupa por especialidade.
A gestão cadastra datas de folga e ausência no perfil, com status De folga.
Sem preferência, a distribuição equilibra os responsáveis habilitados; com
preferência, usa a cobertura quando necessário. Atendimento sem responsável
é retomado automaticamente quando alguém habilitado fica disponível.
O editor avisa quando faltam responsáveis ou cobertura.

`wwwroot/workspace-ui.css`, carregado depois dos estilos dos módulos, define o cabeçalho, as alturas do espaço de trabalho, os pontos de adaptação e o tratamento compartilhado de superfícies, texto e ações. A mudança não exige bibliotecas, fontes remotas ou novas dependências.

Há link para saltar ao conteúdo, foco de teclado, identificação da ficha com `aria-controls`/`aria-expanded` e respeito à preferência de redução de movimento. O atualizador de arquivos em Development inclui o novo CSS.

## Evolução omnichannel

WhatsApp continua sendo o único canal implementado. Instagram e Messenger aparecem em Canais como **Planejado / Canal ainda não disponível**, sem botões de conexão ou promessa de integração ativa.

Para a próxima etapa, será necessário adicionar identidade e capacidade por canal, conexão/autorização do provedor, eventos de recebimento/entrega, regras de composição e vínculo de múltiplas identidades ao contato. O canal deverá acompanhar cada conversa na lista, no cabeçalho e nos relatórios; a aparência atual não implementa esses serviços.

## Editor visual de atendimento e agenda

Atendimento e agenda agora abre um mapa de nós conectados: mensagem de boas-vindas,
escolhas do paciente e responsáveis por especialidade. Selecionar um nó abre apenas
seus campos no painel de edição. Alterações de texto, preferência e cobertura
atualizam o mapa sem apagar os outros destinos. Opções sem responsáveis ou sem
cobertura recebem um aviso visual.

O mapa permite arrastar nós, deslocar a área com o mouse, ampliar, reduzir,
enquadrar e reorganizar. As posições são locais à tela: não mudam as regras de
encaminhamento nem são gravadas como parte do atendimento. Menus antigos com
etapas adicionais continuam representados e preservados no salvamento.

Expediente e Agenda e lembretes têm abas próprias. Expediente mantém seu
salvamento separado; menu e lembretes usam Salvar fluxo de atendimento. A prévia
do WhatsApp abre em uma janela. No celular, um seletor de etapas acompanha o
mapa e o painel aparece abaixo dele. Navegar pelo seletor não cria um rascunho.
Ao tentar salvar campos obrigatórios vazios, o editor revela a etapa e move o
foco ao primeiro campo inválido. Novas opções encaminham ao atendimento humano.

Os módulos `flow-editor.js` e `flow-editor.css` usam os campos e a API já existentes,
sem dependências adicionais ou alteração da política de segurança de conteúdo.
O atualizador de Development monitora os dois arquivos e preserva rascunhos.

Validação desta etapa: 599 testes do CRM e 140 testes JavaScript aprovados. Os novos
testes cobrem conexões de nove
especialidades, compatibilidade com submenus, avisos de cobertura, serialização
de opções ocultas e inclusão de destinos. No navegador foram conferidos seleção,
edição, troca de abas sem perda do rascunho, zoom, arraste, organização, prévia,
remoção/inclusão e foco em campos inválidos. Em 390 × 844, o seletor funciona e a
página mantém a largura do dispositivo. Rascunhos da aba anterior foram preservados;
os testes de interface não salvaram configurações nem enviaram mensagens.

![Fluxo visual e painel de especialidade](ui/fluxo-visual-desktop.jpg)

![Fluxo visual no celular](ui/fluxo-visual-mobile.jpg)

## Opções e especialidades editáveis

O lápis de cada destino abre o painel e coloca o foco em Texto da opção no WhatsApp.
O texto da opção e a Especialidade de destino são independentes. Renomear permite
editar o nome da especialidade no CRM; Nova especialidade cria um cadastro e o
seleciona no destino em edição. Alterações do texto ou do destino usam Salvar fluxo;
o nome da especialidade tem seu próprio salvamento explícito na janela de edição.

Os códigos das especialidades existentes continuam os mesmos, assim como vínculos
com atendentes, cobertura e agendamentos. Nomes personalizados ficam em uma camada
local persistida e sobrevivem à sincronização; atividade e códigos do sistema da
clínica continuam sendo respeitados. Novas especialidades são cadastros do CRM e
não criam serviços no sistema externo da clínica. As duas operações são restritas
à gestão, com proteção CSRF, controle de versão, auditoria e rejeição de nomes vazios
ou duplicados. Erros ficam visíveis na janela e mantêm o texto digitado.

Validação: 607 testes do CRM e 141 JavaScript aprovados. Em uma segunda demonstração
isolada, com envio desativado, foram criadas/renomeadas especialidades, editadas opções,
salvo o fluxo e recarregado o navegador: texto, código, nome, responsável e cobertura
permaneceram. Nome duplicado foi rejeitado sem alteração do cadastro. Após restabelecer
a sessão da prévia principal, as nove opções do rascunho foram restauradas e conferidas
contra a cópia preservada. Os dados de teste não foram aplicados nessa prévia.

![Edição de opção e especialidade](ui/fluxo-opcao-especialidade-editaveis.jpg)

## Referências

- [Respond.io: organização da Inbox](https://respond.io/help/inbox/getting-started-with-inbox): lista, conversa e contexto do contato.
- [SplitAPP: atendimento, CRM e automação](https://lp.splitapp.com.br/): continuidade do contexto entre atendimento e relacionamento.

São referências de organização do produto; a implementação usa os componentes e o logo do SemDor.

## Verificação

Ambiente local Development, `CRM_DEMO=true`, `CRM_SEND_ENABLED=false`, banco isolado em pasta temporária, somente dados fictícios.

- 133 testes JavaScript aprovados e verificação de sintaxe do `app.js`. A revisão adiciona cobertura para horário relativo, deduplicação de etiquetas, escape de conteúdo e preservação de alertas operacionais.
- 597 testes .NET aprovados: 577 do CRM e 20 da ponte.
- 37 testes Python: execução aprovada, 1 teste ignorado.
- Após o encaminhamento por especialidade com cobertura: 599 testes do CRM
  e 134 testes JavaScript aprovados; telas de cobertura e folgas conferidas
  no desktop e em 390 × 844, sem rolagem horizontal. Alterações não salvas
  na aba original foram preservadas; a nova interface foi conferida em outra aba.
- Verificação no navegador em 1440 × 950, 1280 × 900, 390 × 844 e 320 × 780: navegação, menus/Escape, filtros por especialidade e leitura, abertura, preservação do rascunho ao mudar de página e retorno à lista. A etapa anterior também verificou Canais, atribuição, envio simulado e ficha móvel.

![Atendimento no desktop](ui/atendimento-desktop.png)

![Atendimento no celular](ui/atendimento-mobile.png)

As imagens contêm exclusivamente nove conversas fictícias de um banco temporário de demonstração. A entrega não altera serviços em produção.
