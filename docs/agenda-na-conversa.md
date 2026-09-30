# Agenda e novos agendamentos na conversa

Implementado em 30 de setembro de 2026 para a recepção consultar horários e criar agendamentos no Clínico sem sair do atendimento no CRM. A primeira etapa está disponível para teste local com dados fictícios. A integração real permanece desativada; nenhuma migração foi aplicada ao banco da clínica e nenhum paciente recebeu mensagens nesta verificação.

## Uso pela recepção

1. Abra uma conversa e assuma o atendimento humano.
2. Clique em **Agendar**. Selecione o paciente vinculado ao telefone. Telefones compartilhados exigem seleção explícita. O paciente pode ainda não ter nenhuma consulta anterior.
3. Escolha modalidade, especialidade quando necessária, profissional, sala opcional e duração. Filtre datas, dias da semana e faixa de horário. Os atalhos Manhã, Tarde e Após 17h preenchem os horários.
4. Busque vagas. A consulta considera jornada, bloqueios, ocupação do profissional, capacidade da sala, conflitos do paciente e reservas ativas.
5. Clique no horário para reservar por cinco minutos. A reserva tem contagem regressiva e pode ser liberada antes do prazo. Fechar o painel não cancela a reserva; ela continua no histórico e expira pelo relógio do servidor.
6. Confirme o paciente e o horário combinado antes de clicar em **Confirmar no Clínico**. O número do agendamento aparece somente após a confirmação da clínica.

O calendário mostra dia ou semana a partir da data escolhida, com filtros por profissional e sala. Distingue ocupação, bloqueio e reserva. Dados identificáveis de outros pacientes não são exibidos. A atualização ocorre a cada 30 segundos enquanto o painel está aberto e após ações da atendente. Uma faixa vazia não é uma garantia de disponibilidade: a busca e a gravação fazem a conferência final.

O rascunho da conversa é preservado. Nenhuma mensagem é enviada automaticamente ao reservar ou agendar. A atendente utiliza o envio humano já existente no CRM para informar o paciente.

## Proteções implementadas

- O CRM deriva o telefone da conversa autenticada e exige acesso à fila, responsabilidade pelo atendimento e conversa aberta. O navegador não pode escolher outro telefone no pedido.
- O Clínico confere paciente, telefone, profissional ativo, modalidade e especialidade válidas e habilitações profissionais, tanto na busca como na confirmação.
- A busca permite até 60 dias à frente e retorna até 80 horários, com duração entre 5 e 240 minutos. A consulta de vagas vence em cinco minutos. Sem jornada declarada, a presunção de segunda a sábado, 07h às 20h, é exibida à atendente.
- Reservas são persistidas no Clínico, separadas de consultas e faturamento. O vencimento não depende de um processo de limpeza. Um paciente só pode manter uma reserva ativa por vez.
- A aquisição e a confirmação usam transações. No PostgreSQL, a ponte bloqueia gravações concorrentes na tabela de agendamentos durante a conferência e gravação. Uma proteção no banco impede que a recepção ocupe uma reserva ativa, inclusive em clientes antigos e com agenda não protegida. A capacidade da sala e a sobreposição do paciente também são consideradas.
- O mesmo pedido nunca prolonga uma reserva nem gera uma segunda consulta. Reserva, liberação e confirmação têm resultado consultável. Se a resposta se perder, **Conferir resultado** recupera o pedido persistido; uma confirmação incerta impede iniciar outra reserva para o paciente até a conciliação.
- Uma atendente que assumir a conversa pode consultar o resultado de uma reserva anterior. Para modificar uma reserva de outra atendente, aguarda a expiração e faz outra reserva. Não há transferência silenciosa da autoria.
- Criar o agendamento não faz check-in. O serviço de agenda do Clínico mantém suas regras existentes, inclusive a opção de gerar guias na marcação quando configurada.
- A IA continua suspensa. Esta funcionalidade não chama modelos nem depende de OpenAI.

## Contratos e configuração

No CRM, as rotas ficam em `/api/conversations/{id}/booking`: histórico, `catalog`, `calendar`, `slots`, `hold`, `status`, `release` e `confirm`. As gravações mantêm a proteção de sessão e CSRF existente.

Na ponte canônica do repositório Clinica, as mesmas operações ficam em `/crm/v1/booking`. São chamadas privadas autenticadas. O contrato compartilhado foi atualizado nos dois repositórios. A ponte histórica copiada no CRM não deve ser publicada.

`CRM_BOOKING_ENABLED=true` é necessário **no CRM e na ponte**. O padrão é desabilitado. Também são necessárias as configurações existentes de conexão privada e a migração `20260930195432_ReservasAgendaCrm`. A migração cria a tabela, os vínculos e a proteção de reservas no banco. Ela foi gerada e revisada, mas não aplicada ao banco real.

Antes de ativar em produção, validar em PostgreSQL de homologação: execução e reversão da migração; disputa entre CRM e recepção em computadores diferentes; capacidade de sala; perda de conexão após gravação; expiração; alteração de jornada e bloqueio durante a reserva; permissões do usuário do banco. A duração dos bloqueios deve ser medida, pois a primeira versão serializa as alterações da ponte na tabela de agendamentos.

Desabilitar a flag interrompe novos pedidos pela integração. Reservas existentes continuam protegidas até vencerem, no máximo cinco minutos. Preservar os registros de reservas e recibos para auditoria; não reverter a migração enquanto houver processos usando esses contratos.

## Verificação

As verificações finais passaram: 557 testes .NET do CRM, 68 da ponte canônica e 126 testes JavaScript. A solução completa do Clínico compilou sem erros, com 38 avisos preexistentes. O modelo do banco está alinhado à migração gerada.

Testes automatizados exercitam disputa de duas conexões, duas confirmações simultâneas, gravação direta da recepção durante uma reserva, expiração sem renovação por repetição, perda de resposta, telefone compartilhado, identidade e autoria, revalidação de bloqueios e privacidade do calendário.

O teste no navegador percorreu a interface real do CRM, sua API, a ponte de teste usando `ClinicBookingBridge` e um banco SQLite separado. Buscou horário após 17h, reservou, confirmou o agendamento e verificou sua aparição no calendário. O rascunho permaneceu intacto, sem envio de mensagem. Não houve erro de JavaScript após a correção da inicialização do painel.

O projeto `tools/Clinica.Crm.BookingDemo`, no Clinica, oferece uma ponte local com dados fictícios, sem conexão PostgreSQL ou credenciais reais. Exige `CRM_BOOKING_FIXTURE=true` e atende apenas em `127.0.0.1:5191`. Não é componente de produção. Os testes SQLite e o percurso no navegador não comprovam o comportamento de concorrência do PostgreSQL em produção.

## Próximas etapas

Continuam fora desta entrega: cadastro de novos pacientes pelo CRM, busca entre vários profissionais de uma vez, lista de espera integrada, sessões recorrentes pela conversa, transferência de reservas entre atendentes, sincronização incremental por eventos e distribuição versionada dos contratos. O paciente precisa existir no Clínico, com o telefone corretamente cadastrado.

A leitura geral antiga de agenda e contexto ainda cobre aproximadamente 32 dias; a nova busca permite 60 dias e o novo calendário consulta diretamente a ponte. Essa diferença deve ser considerada ao consultar uma marcação distante no painel antigo.
