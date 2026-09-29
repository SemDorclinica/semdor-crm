# Menu, especialidades e agenda da clínica

## O que está disponível no CRM

- **Automação:** editar saudação, até nove opções numeradas, fila, atendente e especialidade de cada opção. Salvar com “Menu ativo” inicia o fluxo para mensagens novas ou conversas reabertas; em uma conversa sem responsável, o paciente também pode escrever `MENU`.
- O paciente responde com o número. A escolha usa o menu que ele recebeu, mesmo que a gestão edite a configuração depois. A atendente precisa estar disponível e habilitada na fila. Caso contrário, a conversa fica nessa fila para atendimento humano.
- Uma atendente pode assumir a qualquer momento. A automação não toma o atendimento dela. Mensagens repetidas do provedor não disparam um segundo menu.
- **Especialidade:** selecionar na lateral do atendimento. Aparece como etiqueta roxa na lista e na busca. É o assunto daquele atendimento; não é diagnóstico nem prioridade clínica. Não altera o cadastro clínico do paciente.
- **Equipe:** o administrador já pode editar perfis e filas; supervisores e administradores podem configurar automações. Atendentes não podem alterar esse fluxo.
- **Agenda:** horários sincronizados, busca por paciente, filtro por dia e situação. Na conversa aparecem horários associados ao mesmo telefone, com nome e identificador para conferir pacientes que compartilham um número.
- A gestão vê o histórico de automações e pode repetir a sincronização de uma resposta que falhou, reutilizando o mesmo comando. Mensagens com resultado incerto não são reenviadas automaticamente.

## Confirmação e cancelamento

1. A agenda da clínica é a fonte dos horários; o CRM consulta os próximos 32 dias.
2. O trabalhador consulta a fonte a cada minuto e verifica trabalhos pendentes a cada 15 segundos.
3. Horários futuros que entram na faixa das próximas 24 horas recebem um único lembrete por revisão do agendamento, quando o envio estiver habilitado e houver um modelo aprovado compatível. Se o computador ficou desligado, o processamento pode ocorrer mais tarde; não envia para horários passados.
4. Antes de enviar, o CRM confere novamente a agenda. Remarcação, cancelamento ou confirmação anterior impedem o lembrete antigo.
5. O texto inclui um código específico: `CONFIRMAR A1B2C3D4E5F6` ou `CANCELAR A1B2C3D4E5F6` (exemplo fictício).
6. A resposta só se aplica àquela conversa e horário. Um “2”, “não”, silêncio ou texto ambíguo não cancela uma consulta.
7. A ponte valida telefone, horário, revisão e situação no banco clínico. Não altera horário passado, paciente que já chegou, atendimento iniciado ou realizado.
8. **Confirmar intenção de comparecer não chama `ConfirmarPresencaAsync`**, não registra chegada e não gera atendimento ou faturamento. Registra a resposta em `ContatoCampanha`, que a clínica já usa para confirmação.
9. Cancelar chama `AgendaService.CancelarAsync`, preserva a linha da agenda, gera auditoria e reaproveita as regras existentes das guias. Não cancela outros horários nem uma série inteira.
10. O paciente recebe a confirmação do resultado somente após a clínica aceitar a atualização. Se houver conflito, a gestão vê a pendência no CRM.

O envio aceito pela Infobip também gera uma ação para registrar o lembrete na confirmação da clínica. Envios já registrados por outro canal são respeitados ao planejar os lembretes. **Não operar simultaneamente as rodadas de e-mail e WhatsApp na ativação:** ainda existe uma janela entre o envio e sua sincronização na fonte; a coordenação entre provedores não é uma transação única.

## Modelo para cadastrar na Infobip

Nome sugerido: `confirmacao_consulta`. Idioma: `pt_BR`. Corpo de texto, sem cabeçalho e sem botões nesta implementação:

> Olá, {{1}}! Seu horário na Clínica SemDor está agendado para {{2}}. {{3}}

Parâmetros: primeiro nome; data e hora de Brasília; instruções com os códigos de confirmação e cancelamento. A prévia do menu é uma mensagem de texto numerada, não uma lista de botões interativos.

O menu é uma mensagem de atendimento, enviada na janela iniciada pelo paciente. O lembrete usa sempre um modelo aprovado. Referência: [tipos de mensagens da Infobip](https://www.infobip.com/docs/whatsapp/message-types-and-templates).

## Conectar o servidor externo

O usuário confirmou que Clinica e clinica-site usam o mesmo servidor externo. A integração deve apontar para esse banco único. Não há uma segunda agenda no site para manter em paralelo; os consumidores que leem esse banco verão o cancelamento ao atualizar. A apresentação da confirmação no portal depende da tela consultar o registro de contato; não foi adicionada uma tela pública para pacientes.

Novo projeto: `src/Clinica.Crm.Bridge`. Ele usa os modelos e os serviços existentes da clínica. Não cria bancos, não executa migrations e não publica novas rotas do site. Escuta em `127.0.0.1:5190`, exige chave Bearer de no mínimo 32 caracteres e rejeita conexões não locais.

Configuração no servidor:

- `CRM_BRIDGE_KEY`: segredo exclusivo da ligação CRM/ponte.
- `ConnectionStrings__Clinica`: conexão com o banco correto da clínica, com acesso necessário para consultar agenda/catálogo, registrar contatos/auditoria e executar as regras de cancelamento.
- `TZ=America/Sao_Paulo`.

Configuração do CRM local, no arquivo externo `~/.codex/secrets/clinica-crm-agenda.env`:

- `CRM_CLINIC_URL`: endereço privado da ponte. Para o desenvolvimento local, use um encaminhamento SSH autenticado para a porta local do servidor; nunca exponha 5190 publicamente.
- `CRM_CLINIC_KEY`: mesma chave configurada no servidor.

O inicializador local carrega esse arquivo opcional e abre o encaminhamento privado por `tools/conectar-agenda-privada.ps1`. Enquanto os campos estiverem vazios, a tela informa “Conexão com a agenda pendente”. Para lembretes contínuos, o CRM e a ponte precisam estar em execução; o localhost atual depende deste computador ligado. Se a conexão SSH cair, reinicie o inicializador para restabelecê-la; o CRM sinaliza indisponibilidade e exige agenda atualizada antes de enviar lembretes.

### Instalação verificada em 29/09/2026

- Ponte ativa no servidor `vps69933`, serviço `clinica-crm-bridge.service`, com inicialização pelo systemd.
- Executável independente em `/opt/clinica-crm-bridge/current`; não depende de instalar .NET no servidor.
- Escuta somente em `127.0.0.1:5190`. Acesso sem chave retornou HTTP 401. Conexão local feita por SSH com a identidade já existente de `clinica-admin` e verificação da chave do servidor.
- Usuário exclusivo `clinica-crm`, sem shell interativo; PostgreSQL por autenticação peer, sem senha do banco. Leitura das sete tabelas necessárias, atualização somente da coluna Status em Agendamentos, inserção/atualização de ContatosCampanha e inserção de Auditoria. Nenhum privilégio de superusuário, exclusão ou alteração de esquema foi concedido.
- Configuração do serviço fora do repositório, acessível apenas ao root. Chave exclusiva no arquivo local de segredos. Arquivo temporário com a chave removido do estágio após aceitação.
- Leitura real: 213 horários no intervalo consultado e 7 especialidades; sincronização recebida pelo CRM local. Esses números são evidência da instalação, não totais fixos.
- O serviço da clínica permaneceu ativo. Não foram executadas migrations nem confirmadas/canceladas consultas reais na verificação. Os caminhos de escrita foram testados apenas no banco isolado; ainda precisam de homologação controlada com PostgreSQL antes de ativar cancelamentos reais.
- Menu e lembretes continuam pausados. Mantida a restrição de envio ao telefone de teste.
- O cancelamento automático recusa horários com AtendimentoId já associado, mesmo se o atendimento ainda não tiver começado; esses casos precisam de conferência humana.

O instalador `deploy/crm/install-private-bridge.py` é específico deste pacote/versão e recusa sobrescrever uma instalação existente. A primeira execução precisou corrigir a permissão de travessia dos diretórios, realizada por `verify-private-bridge.py`; o instalador foi corrigido. Para interromper a ponte, use `systemctl stop clinica-crm-bridge.service`. Isso não interrompe o serviço da clínica nem apaga dados.

O piloto mantém o bloqueio de envios para apenas `INFOBIP_TEST_RECIPIENT`. Não altera nem amplia os destinatários. O número compartilhado de teste não foi convertido em número de produção. O menu e o lembrete começam pausados até a gestão configurar seus destinos e ativá-los.

## Validação realizada

- Testes de menu, deduplicação, disponibilidade, propriedade da conversa, catálogo e permissões.
- Testes de lembrete, janela de 24 horas, modelo aprovado, envio único, registro de envio na clínica e retomada após interrupção.
- Testes da ponte em banco SQLite isolado: confirmação sem faturamento, cancelamento idempotente, conflito após remarcação, telefone divergente, chegada já registrada, reutilização indevida de comando e catálogo dinâmico.
- Auditoria humana desconsidera as mensagens do assistente como respostas de funcionárias.
- Jev recebeu apenas código-fonte. Relatório: `docs/crm-clinic-jev.json`. Isso não substitui a homologação com PostgreSQL e a Infobip do ambiente real.

Nenhuma consulta real foi confirmada ou cancelada para testar esta implementação. Nenhum dado de paciente foi enviado ao Jev.
