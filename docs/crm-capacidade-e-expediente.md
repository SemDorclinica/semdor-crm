# Capacidade e expediente da recepção

Em Configurações → Equipe e acessos, administradores definem o limite de
atendimentos simultâneos de cada conta (0 a 200; zero é sem limite).
Uma conversa aberta com responsável ocupa uma vaga, em qualquer fila.
Concluir ou transferir para a fila/outra pessoa libera a vaga.

Regras automáticas e destinos fixos do menu só atribuem uma nova conversa a
quem está disponível, com sessão e sinal recente, habilitado na fila e abaixo
do limite, dentro do expediente. Se ninguém pode
receber, o paciente permanece na fila escolhida. Atribuição manual, tomada
humana, novo atendimento, reabertura e transferência para outra pessoa também
verificam capacidade no servidor. Respostas nas conversas já assumidas
continuam disponíveis se o limite for reduzido. A carga e a atribuição são
verificadas na mesma transação SQLite, inclusive entre conexões independentes.

Gestão recebe a carga global da equipe; atendentes recebem apenas a própria
carga global. Nas demais contas, a tela distingue o volume de conversas que a
sessão pode consultar. A disponibilidade é uma escolha da conta; ela não
comprova presença online. O controle de [conexão e sessões](crm-presenca-e-sessoes.md)
exige sinal autenticado de até 120 segundos para novas atribuições automáticas.
Liberação de vagas não distribui automaticamente as
conversas antigas da fila; a recepção continua escolhendo seus atendimentos.

## Expediente

Em Configurações → Atendimento e agenda, a gestão cadastra intervalos semanais,
pausas de almoço, datas sem expediente e uma mensagem de ausência. Horário de
Brasília; início inclusivo e fim exclusivo. Intervalos que cruzam meia-noite
precisam ser separados em dois dias. A configuração começa desligada e sem
horários presumidos. Ativar exige pelo menos um intervalo válido.

Fora do expediente, o menu usa a mensagem cadastrada e mantém as escolhas de
clínica/especialidade. Novas atribuições automáticas ficam na fila; conversas
já assumidas conservam o responsável. A recepção pode assumir e responder
manualmente, respeitando capacidade e janela do WhatsApp. Jade permanece
observadora. O aviso determinístico não é uma resposta gerada pelo modelo.

Avisos que dependem de horário registram versão e situação na fila de envio.
Se a configuração ou a situação mudar antes da reserva, o aviso antigo não é
enviado e um menu obsoleto passa para a fila humana. Não há reenvio automático
de resultados incertos. O aviso de ausência já presente no menu não é repetido
após HUMANO, desde a última resposta humana ou conclusão. Uma nova intervenção
humana permite outra confirmação de encaminhamento. A instrução existente de
possível emergência conserva prioridade.

Expediente possui versão/auditoria e fica separado da configuração do menu.
Alterações em outra sessão não sobrescrevem rascunhos locais. Alterar o menu
não remove o calendário. Os indicadores conservam **tempo corrido**. A etapa
seguinte acrescenta [medição em expediente](crm-tempos-em-expediente.md), com
histórico prospectivo e amostra explícita, sem presumir horários antigos.

## Validação e limites

34 testes .NET específicos cobrem capacidade, concorrência, permissões HTTP,
continuidade, calendário, avisos e persistência. Sete testes de interface
cobrem carga, formulário, Brasília e rascunhos; o teste existente de saída
também cobre o novo rascunho. A revisão do Jev está em
`docs/capacidade-expediente-jev.json`, referente à etapa publicada em
`72c7b70`, com probabilidades/confiança preservadas. As mudanças posteriores
de medição têm revisão em `docs/indicadores-expediente-jev.json`.
Ela não substitui a verificação do servidor nem a homologação da equipe.
Na revisão atual, o Jev marcou `capacidade_atomica` como `falha`, com confiança
0,35, sem fornecer justificativa textual. Essa divergência fica registrada.
A conferência do código identifica `BeginTransaction(deferred: false)` antes
da leitura de perfil/carga e a gravação na mesma conexão antes do commit.
O teste com duas instâncias e conexões independentes confirma um vencedor e
uma recusa 409 na disputa pela última vaga. A revisão isolada não é tratada
como aprovação dessa propriedade.

Não há redistribuição de fila antiga, escala individual de turnos, ajustes
retroativos de SLA, prova de presença, feriados importados ou entrega oficial
comprovada nesta etapa. Calendário/limites reais ainda precisam ser cadastrados
pela operação; a instalação segue em piloto. Em reversão para código antigo,
não use o editor antigo de equipe para alterar perfis: ele não conhece o campo
de limite e pode removê-lo ao regravar o perfil. Os dados continuam no backup.
