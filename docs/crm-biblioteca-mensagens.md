# Biblioteca de mensagens SemDor

## Disponível no CRM

Configurações > Respostas salvas contém 27 respostas para recepção, agendamento, financeiro, recall, especialidades, marketing e atendimento. A instalação usa identificadores estáveis e não substitui respostas editadas ou arquivadas. O botão de importação não duplica registros.

Na conversa, Respostas rápidas permite buscar e filtrar por categoria. O texto entra no rascunho para revisão antes do envio. Apenas `{{nome}}` e `{{atendente}}` são substituídos automaticamente. Valores, convênios, endereço e orientações clínicas não foram inventados.

Configurações > Modelos WhatsApp reúne 12 rascunhos em português, separados entre utilidade e marketing. Cada modelo contém finalidade, variáveis, exemplos, texto e botões quando aplicáveis. A tela permite copiar, baixar o pacote e consultar o estado real por remetente na Infobip. Ela não publica modelos nem dispara campanhas.

## Menu interativo

No piloto, o menu está ativo com Agendar, Remarcar / cancelar e Falar com recepção. Destinos, responsáveis e especialidades da configuração anterior foram preservados. Até três títulos de 20 caracteres usam botões nativos; mais opções ou títulos maiores usam lista. Títulos acima de 24 caracteres ficam na descrição da opção, preservando o texto integral. O formato por texto permanece selecionável.

Cada opção enviada recebe um identificador ligado ao menu daquela conversa. Respostas de outro menu não encaminham o atendimento. Escolhas não cancelam consultas: o botão Remarcar / cancelar apenas encaminha à fila. Conversas assumidas por uma atendente não recebem novo menu. A janela de 24 horas, a restrição ao destinatário de teste e o controle de envio incerto permanecem ativos.

## Confirmação da agenda

`semdor_confirmacao_24h` usa dois campos: primeiro nome e data/hora juntas. Os botões Confirmar, Remarcar e Cancelar levam identificadores internos vinculados ao agendamento; códigos não aparecem no texto do paciente. Modelos antigos de três campos continuam aceitos. O modelo por texto mantém as instruções no terceiro campo. Lembretes continuam pausados até aprovação e conferência no remetente correto.

## Recall e marketing

`semdor_recall_retorno` é o modelo preparado para a automação. É genérico para retorno, BSV e acupuntura e não revela o histórico do paciente. Os convites incluem PARAR e devem ser usados com contatos autorizados. A rotina de recall e o envio manual de templates classificados pela Infobip como MARKETING respeitam pedidos PARAR; a criação da biblioteca não habilita campanhas em massa ou altera o consentimento clínico. Pedidos de interrupção em atendimento manual também precisam ser respeitados pela equipe.

## Limitação do número de teste

A Infobip informa que remetentes compartilhados não permitem criar templates próprios. Os modelos locais são rascunhos prontos para cadastro em remetente dedicado e aprovação da Meta. Não foram apresentados como aprovados e nenhum disparo de campanha foi feito nesta entrega.

Fontes: [cadastro de modelos e restrição do número compartilhado](https://www.infobip.com/docs/tutorials/send-whatsapp-template-messages), [categorias](https://www.infobip.com/docs/whatsapp/compliance/template-compliance), [botões nativos](https://www.infobip.com/developers/blog/how-to-send-a-whatsapp-message-with-interactive-buttons-with-python-and-infobip), [listas nativas](https://www.infobip.com/docs/tutorials/send-an-interactive-list-with-whatsapp-api).

## Modelos preparados

### Confirmação com botões

- Nome: `semdor_confirmacao_24h`
- Categoria sugerida: UTILITY
- Idioma: pt_BR
- Uso: Lembrete de uma consulta já marcada. Uso exclusivo pela agenda, com código vinculado ao horário.

Olá, {{1}}! Sua consulta na Clínica SemDor está agendada para {{2}}. Confirme sua presença ou escolha uma das opções abaixo.

Botões, nesta ordem: Confirmar, Remarcar, Cancelar.

Campos: {{1}} Primeiro nome; {{2}} Data e hora juntas.

### Confirmação por texto

- Nome: `semdor_confirmacao_texto`
- Categoria sugerida: UTILITY
- Idioma: pt_BR
- Uso: Alternativa ao modelo com botões, vinculada ao horário pela automação.

Olá, {{1}}! Sua consulta na Clínica SemDor está agendada para {{2}}. {{3}}

Campos: {{1}} Primeiro nome; {{2}} Data e hora juntas; {{3}} Instruções com código do agendamento.

### Agendamento registrado

- Nome: `semdor_agendamento_registrado`
- Categoria sugerida: UTILITY
- Idioma: pt_BR
- Uso: Enviar somente depois de confirmar a reserva na agenda.

Olá, {{1}}! Seu agendamento na Clínica SemDor foi registrado para {{2}}. Se precisar de informações sobre esse atendimento, responda a esta mensagem.

Campos: {{1}} Primeiro nome; {{2}} Data e hora confirmadas.

### Remarcação concluída

- Nome: `semdor_remarcacao_registrada`
- Categoria sugerida: UTILITY
- Idioma: pt_BR
- Uso: Enviar depois de registrar a alteração no sistema da clínica.

Olá, {{1}}! Conforme combinado, seu agendamento na Clínica SemDor foi alterado para {{2}}. Se precisar de ajuda com esse horário, responda por aqui.

Campos: {{1}} Primeiro nome; {{2}} Nova data e hora confirmadas.

### Cancelamento concluído

- Nome: `semdor_cancelamento_registrado`
- Categoria sugerida: UTILITY
- Idioma: pt_BR
- Uso: Enviar somente após verificar o cancelamento no sistema.

Olá, {{1}}! Conforme sua solicitação, o agendamento de {{2}} na Clínica SemDor foi cancelado. Para esclarecer qualquer informação sobre essa solicitação, responda por aqui.

Campos: {{1}} Primeiro nome; {{2}} Data e hora canceladas.

### Horário solicitado disponível

- Nome: `semdor_horario_solicitado`
- Categoria sugerida: UTILITY
- Idioma: pt_BR
- Uso: Somente para quem pediu aviso de disponibilidade; não usar em campanha genérica.

Olá, {{1}}! Sobre o horário que você solicitou à Clínica SemDor, temos a opção de {{2}}. Você consegue comparecer? A reserva depende da sua resposta e da confirmação da equipe.

Campos: {{1}} Primeiro nome; {{2}} Data e hora disponíveis.

### Recall e retorno à clínica

- Nome: `semdor_recall_retorno`
- Categoria sugerida: MARKETING
- Idioma: pt_BR
- Uso: Convite autorizado para retorno, BSV ou acupuntura. Não menciona histórico ou procedimento do paciente.

Olá, {{1}}! Aqui é da Clínica SemDor. Gostaria de conversar com nossa equipe sobre um novo agendamento? Responda por aqui e ajudaremos você. Para não receber novos convites, responda PARAR.

Campos: {{1}} Primeiro nome.

### Convite para agendamento

- Nome: `semdor_convite_agendamento`
- Categoria sugerida: MARKETING
- Idioma: pt_BR
- Uso: Para contatos que autorizaram receber comunicações da clínica. Conferir disponibilidade antes de informar horários.

Olá, {{1}}! A Clínica SemDor está à disposição para ajudar com seu próximo agendamento. Quer consultar os horários disponíveis? Responda a esta mensagem. Para deixar de receber convites, responda PARAR.

Campos: {{1}} Primeiro nome.

### Informações sobre acupuntura

- Nome: `semdor_acupuntura_informacoes`
- Categoria sugerida: MARKETING
- Idioma: pt_BR
- Uso: Campanha informativa para contatos autorizados, sem promessas de resultado.

Olá, {{1}}! Gostaria de informações sobre os atendimentos de acupuntura na Clínica SemDor? Nossa equipe pode esclarecer como agendar uma avaliação. Responda por aqui. Para não receber novas mensagens desse tipo, responda PARAR.

Campos: {{1}} Primeiro nome.

### Informações sobre avaliação

- Nome: `semdor_avaliacao_dor`
- Categoria sugerida: MARKETING
- Idioma: pt_BR
- Uso: Convite informativo; não usar para afirmar condição de saúde ou indicar tratamento.

Olá, {{1}}! A equipe da Clínica SemDor pode ajudar com informações sobre consultas e avaliações na clínica. Deseja conversar sobre disponibilidade e condições de atendimento? Responda por aqui. Para não receber convites, responda PARAR.

Campos: {{1}} Primeiro nome.

### Retomar interesse

- Nome: `semdor_retomada_contato`
- Categoria sugerida: MARKETING
- Idioma: pt_BR
- Uso: Retomar contato autorizado; conferir se a solicitação já foi resolvida e evitar insistência.

Olá, {{1}}! Aqui é da Clínica SemDor. Você ainda tem interesse em conversar com nossa equipe sobre um agendamento? Estamos à disposição por aqui. Para não receber novos convites, responda PARAR.

Campos: {{1}} Primeiro nome.

### Avaliação do atendimento

- Nome: `semdor_feedback_atendimento`
- Categoria sugerida: UTILITY
- Idioma: pt_BR
- Uso: Feedback sobre um atendimento específico recente, sem promoção ou incentivo.

Olá, {{1}}! Sobre o atendimento da Clínica SemDor em {{2}}, conseguimos ajudar com sua solicitação? Sua resposta nos ajuda a melhorar o atendimento.

Campos: {{1}} Primeiro nome; {{2}} Data do atendimento.

## Validação

85 testes do CRM passaram, incluindo formato de botões e listas, resposta por identificador, isolamento entre conversas, janela expirada e lembrete com dois campos. A instalação da biblioteca foi executada novamente e adicionou zero duplicatas. O piloto usa a compilação MessageReadyV2.

## Escolha de modelos dentro do atendimento

O botão **Modelos WhatsApp** abre uma biblioteca com busca por nome, assunto e conteúdo, filtros de origem e finalidade e uma prévia lateral. A biblioteca da clínica aparece primeiro; os modelos adicionais do provedor ficam em **Outros da Infobip**. **Prontos para enviar** mostra somente os modelos aprovados e compatíveis com envio manual.

A combinação usa nome e idioma exatos. O texto e a categoria registrados na Infobip prevalecem. Os títulos e campos descritivos da clínica são usados quando correspondem ao modelo registrado. Campos de modelos diferentes usam rótulos neutros, sem preencher dados do paciente por suposição. Dados incompletos, modelos sem aprovação e lembretes vinculados à agenda mantêm o envio bloqueado. Uma falha de consulta mostra aprovação não verificada, sem afirmar que o modelo está ausente.

A prévia dos modelos pendentes identifica o texto como preparado pela clínica. Na consulta do piloto em 29/09/2026, os 12 modelos SemDor estavam pendentes de cadastro; havia 4 modelos do provedor compatíveis com envio manual. Essa disponibilidade é consultada novamente ao abrir a janela ou atualizar o catálogo.

Validação desta interface: `node --test tests/template-picker.test.cjs` (8 testes), verificação de sintaxe e conferência no navegador de busca, filtros, campos obrigatórios, prévia, resultado vazio, reabertura, atualização e acesso às configurações. Nenhuma mensagem foi enviada durante esses testes.
