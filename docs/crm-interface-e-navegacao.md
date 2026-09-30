# Interface e navegação da central

Entrega de 30/09/2026. O logo oficial foi preservado. A mudança reorganiza a interface do CRM existente e mantém os fluxos de atendimento, agenda, notas, transferência, tarefas e permissões.

## Navegação

- Barra superior com nomes e ícones: Meu dia, Atendimentos, Agenda, Contatos, Recall, Tarefas e Funil.
- Menu Gestão: Visão geral, Operação, Relatórios, IA e treinamento, Auditoria e Envios do Clínico. As regras de acesso existentes continuam valendo.
- Acessos diretos a Canais e Configurações. Canais usa a seção existente de configurações e conserva o endereço `#settings/connections`.
- Busca global, atenção do operador, disponibilidade e conta permanecem no cabeçalho.
- O menu fecha ao escolher uma página, clicar fora ou pressionar Escape. A página selecionada mantém `aria-current`.

## Caixa de entrada

O atendimento está dividido em lista de conversas, histórico/composição e ficha do paciente. O canal atual e a quantidade de números configurados ficam explícitos. Todos os filtros operacionais permanecem disponíveis em um painel recolhível, com contador e resumo dos filtros aplicados. “Encerrados” passa a ter texto visível.

As ações principais continuam junto à conversa. Modelos WhatsApp e oferta de atendimento humano estão em “Mais ações” no compositor. Os identificadores e eventos existentes foram conservados. Rascunhos continuam vinculados à conversa.

Em telas a partir de 1400 px, a ficha aparece ao lado da conversa. Nas demais, abre como painel. No celular, lista e conversa ocupam a tela em momentos diferentes, com botão para voltar. A navegação superior pode rolar horizontalmente; os menus se abrem dentro da tela.

## Base visual

`wwwroot/workspace-ui.css`, carregado depois dos estilos dos módulos, define o cabeçalho, as alturas do espaço de trabalho, os pontos de adaptação e o tratamento compartilhado de superfícies, texto e ações. A mudança não exige bibliotecas, fontes remotas ou novas dependências.

Há link para saltar ao conteúdo, foco de teclado, identificação da ficha com `aria-controls`/`aria-expanded` e respeito à preferência de redução de movimento. O atualizador de arquivos em Development inclui o novo CSS.

## Evolução omnichannel

WhatsApp continua sendo o único canal implementado. Instagram e Messenger aparecem em Canais como **Planejado / Canal ainda não disponível**, sem botões de conexão ou promessa de integração ativa.

Para a próxima etapa, será necessário adicionar identidade e capacidade por canal, conexão/autorização do provedor, eventos de recebimento/entrega, regras de composição e vínculo de múltiplas identidades ao contato. O canal deverá acompanhar cada conversa na lista, no cabeçalho e nos relatórios; a aparência atual não implementa esses serviços.

## Referências

- [Respond.io: organização da Inbox](https://respond.io/help/inbox/getting-started-with-inbox): lista, conversa e contexto do contato.
- [SplitAPP: atendimento, CRM e automação](https://lp.splitapp.com.br/): continuidade do contexto entre atendimento e relacionamento.

São referências de organização do produto; a implementação usa os componentes e o logo do SemDor.

## Verificação

Ambiente local Development, `CRM_DEMO=true`, `CRM_SEND_ENABLED=false`, banco isolado em pasta temporária, somente dados fictícios.

- 129 testes JavaScript aprovados e verificação de sintaxe do `app.js`.
- 597 testes .NET aprovados: 577 do CRM e 20 da ponte.
- 37 testes Python: execução aprovada, 1 teste ignorado.
- Verificação no navegador em 1440 × 950, 1280 × 900 e 390 × 844: navegação, Gestão/Escape, Canais, filtros, abertura e atribuição, preservação do rascunho ao mudar de página, envio simulado, ficha móvel e retorno à lista.

![Atendimento no desktop](ui/atendimento-desktop.png)

![Atendimento no celular](ui/atendimento-mobile.png)

As imagens contêm exclusivamente uma conversa fictícia da demonstração. A entrega não altera serviços em produção.
