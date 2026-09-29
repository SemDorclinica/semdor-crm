# Recepção: navegação, atendimento compacto e agenda

## Entrega

- Atendimento compacto: lateral de 166 px, lista de 270 px e campo de resposta menor no desktop. Busca no histórico recolhível pela lupa. Adaptado também para 1024 px e 390 px.
- Busca global com Ctrl/Cmd K: páginas, conversas, contatos e tarefas pendentes. Acentos ignorados; termos combinados; resultados limitados a 30. Enter abre e Esc fecha. Usa somente registros já autorizados pelas APIs.
- Meu dia: retornos do operador com prazo até hoje, conversas aguardando resposta humana e consultas do dia em Brasília. Mostra a data da sincronização e sinaliza dados antigos.
- Próximo da fila: abre a conversa sem responsável com maior espera, respeitando fila e número selecionados. Não assume a conversa automaticamente.
- Filtros ativos visíveis, com limpeza em uma ação.
- Agenda: filtro de confirmação e painel de consultas futuras sem resposta, incluindo pacientes já avisados. Resposta registrada não é rotulada automaticamente como confirmação de presença.
- Gestão: pedidos de remarcação, falhas e resultados incertos próximos da agenda. Abertura da conversa, registro da solução e retomada de sincronização usam os endpoints protegidos existentes. Não há botão para repetir um lembrete com envio incerto.
- Conexões apresentam WhatsApp; Instagram e Messenger foram retirados desta etapa.

## Integrações e limites

A agenda e o recall continuam usando a conexão já implantada. Esta entrega organiza a operação sobre essa integração, sem alterar tabelas clínicas ou ativar disparos.

Registrar solução de remarcação adiciona o histórico de atendimento; não muda o horário na clínica. A recepção deve ajustar o horário no sistema clínico antes de concluir o pedido. A criação e alteração direta de horários pelo CRM continuam pendentes.

Retomar uma sincronização de confirmação/cancelamento reaplica o comando do paciente ao sistema clínico. Após a aplicação, o fluxo existente pode enviar uma resposta ao paciente. Não repete o lembrete original. As pendências de automação usam as últimas 250 ações e são restritas à gestão.

## Design

[Arquivo editável no Figma](https://www.figma.com/design/x8tFiV52bGiGECoNCvAHSw), frame `4:152`. Logo SemDor e dados fictícios. O desenho foi compactado após o feedback do usuário. Referência de organização: [telas públicas do SplitApp](https://lp.splitapp.com.br/).

## Verificação

- 20 testes JavaScript aprovados: busca, datas em Brasília, escopo de tarefas, prioridade da fila, confirmação e classificação de pendências; regressões de composição e modelos.
- Navegador: busca por Ctrl K/Enter, abertura de conversa/tarefa, filtro Até hoje, limpeza de busca vazia, busca recolhível no histórico e painel de confirmação.
- Layout em desktop, 1024×768 e 390×844, sem overflow horizontal. Console de demonstração sem erros na verificação final.
- Jev: duas revisões de código, 7 e 9 critérios. Relatórios preservam a confiança de cada resposta; são auxiliares, não substituem os testes.
- Nenhuma mensagem real enviada e nenhuma consulta real alterada durante a verificação.

Esta entrega não certifica prontidão para produção.
