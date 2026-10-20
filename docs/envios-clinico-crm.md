# Envios do Clínico pelo servidor do CRM

Implementação local de 30/09/2026. O operador clica no botão do sistema Clínico e o CRM realiza o envio por servidor, inclusive do PDF original. A nova tela **Envios do Clínico** permite acompanhar a solicitação. IA permanece suspensa; nenhuma mensagem real foi enviada e nenhuma implantação de produção foi realizada.

O inventário completo de recepção, documentos, campanhas, financeiro e faturamento está em `docs/envios-pacientes-crm.md` no repositório canônico Clinica. O código Pix sem paciente identificado é a lacuna conhecida de saída: permanece como cópia local até haver seleção explícita de destinatário.

## Configuração

| Configuração | Finalidade |
| --- | --- |
| `CRM_CLINIC_URL` e `CRM_CLINIC_KEY` | Endereço privado e credencial da ponte canônica |
| `CRM_CLINICAL_DISPATCH_ENABLED=true` | Habilita o consumidor de envios; desligado por padrão. **Não** desliga o lembrete das 06:00 nem a mensagem de marcação do CRM |
| `CRM_CLINICAL_CENTRALIZED_CONTACTS=true` | Opcional e separado (out/2026): centraliza lembrete e recall no Clínico — o CRM deixa de planejá-los e bloqueia os que estavam na fila. Padrão: desligado |
| `CRM_SEND_ENABLED=true` | Habilitação geral de envio, respeitando perfil, piloto e destinatário permitido |
| `CRM_CLINICAL_SENDER` | Número remetente cadastrado nas caixas do CRM; obrigatório quando há mais de uma caixa |
| `CRM_PUBLIC_URL` | Endereço HTTPS público para o provedor obter anexos através de links temporários |
| `CRM_CLINICAL_DOCUMENT_TEMPLATE` | Nome do modelo aprovado de categoria UTILITY com cabeçalho DOCUMENT, sem botões e com zero ou um parâmetro de nome no corpo. Na clínica: `semdor_documento` (Meta) |
| `CRM_CLINICAL_DOCUMENT_LANGUAGE` | Idioma do modelo de documento; padrão `pt_BR` |
| `CRM_CLINICAL_TEMPLATES__AgendaViewModel_TEMPLATE` | Modelo de texto aprovado para essa origem. Aceita lista de nomes separados por vírgulas |
| `CRM_CLINICAL_TEMPLATES__AgendaViewModel_LANGUAGE` | Idioma dos modelos dessa origem; padrão `pt_BR` |
| `CRM_SMTP_HOST`, `CRM_SMTP_PORT`, `CRM_SMTP_FROM` | Servidor de e-mail, porta padrão 587 e remetente |
| `CRM_SMTP_USER`, `CRM_SMTP_PASSWORD` | Credenciais do e-mail, somente no servidor; conexão exige TLS |
| `CRM_AI_SUSPENDED=true` | Mantém Jade/Luna e aprendizado suspensos |

Para outras origens, substituir `AgendaViewModel` pelo valor exibido na solicitação: `ConfirmacoesViewModel`, `RetornoViewModel`, `RetornosAMarcarViewModel`, `AcompanhamentoViewModel`, `PainelViewModel`, `FichaPacienteViewModel`, `CampanhasViewModel`, `RetencaoViewModel`, `InadimplenciaViewModel`, `CobrancaDoPacienteViewModel`, `DashboardViewModel` ou `AssinaturaPacienteViewModel`. O duplo sublinhado é o formato de variável de ambiente do .NET; em configuração estruturada, usar a seção `CRM_CLINICAL_TEMPLATES`.

Fora da janela de atendimento, modelos de texto precisam estar aprovados, ter a categoria apropriada e corresponder literalmente ao texto solicitado, exceto pelos campos delimitados `{{1}}`, `{{2}}` etc. O CRM extrai os valores desses campos e não coloca uma mensagem inteira em um modelo genérico. Para campanhas com mais de um texto na mesma origem, configurar os nomes dos respectivos modelos separados por vírgulas. Modelos de texto com botões não são utilizados por este caminho; os fluxos interativos existentes têm seus próprios contratos.

Documento fora da janela usa o cabeçalho PDF do modelo aprovado e o texto desse modelo. Dentro da janela usa o PDF com a legenda preparada pelo Clínico. Nos dois casos, os bytes do arquivo são os mesmos. As regras de janela e modelos estão na [documentação oficial da Infobip](https://www.infobip.com/docs/whatsapp/message-types-and-templates/message-templates).

O cadastro atual de lembretes por e-mail no Clínico continua determinando quando gerar a rodada. Credenciais SMTP não são copiadas da estação para o CRM: devem ser configuradas no servidor. Aceite SMTP não é comprovante de entrega nem leitura; não há webhook de entrega de e-mail nesta versão. O botão administrativo de e-mail de teste do Clínico continua testando seu cadastro SMTP, sem representar envio a paciente.

## Documentos ao paciente (out/2026)

O "Enviar ao paciente…" do Clínico (em todas as telas onde um papel é emitido ou tem 2ª via) abre uma janela com o **e-mail como padrão** e o **WhatsApp (pelo CRM)** como segunda opção, com o aviso de que cada envio pelo WhatsApp é cobrado pela Meta. Escolhido o WhatsApp, o PDF da 2ª via entra na fila com a origem `DocumentoClinico` (receita, atestado, pedido de exame, declaração de comparecimento e os assinados). A folha de infusão não vai ao paciente: é folha interna da enfermagem. Para ligar só isto, sem centralizar lembrete e recall: `CRM_CLINICAL_DISPATCH_ENABLED=true`, `CRM_CLINICAL_DOCUMENT_TEMPLATE=semdor_documento` e o `CRM_PUBLIC_URL` que já existe. Fora da janela de 24 h vai o modelo aprovado na Meta (cabeçalho DOCUMENT, um parâmetro = primeiro nome), lido pela mesma lista de modelos (`RichMessaging.Templates`, que consulta a Meta quando `META_WA_*` está ligado); dentro da janela vai o PDF com a legenda preparada pelo Clínico. **O e-mail de documentos sai do Clínico**, pelo servidor da clínica — o caminho de e-mail deste consumidor não é usado para documentos. A metade clínica está em `Clinica/docs/documentos-ao-paciente.md`.

## Fluxo e acompanhamento

1. O Clínico grava `EnviosPacienteCrm` com identificador estável, paciente, operador, origem e validade de 24 horas.
2. A ponte oferece listagem sem texto/PDF, reserva autenticada e registro do resultado em `/crm/v1/dispatches`.
3. O CRM consulta lotes a cada minuto com o envio ligado e a cada 10 minutos com ele pausado (out/2026 — eram 15 segundos fixos, 5.760 consultas por dia). Quando a ponte não responde, a espera dobra até 15 minutos e o log registra um aviso por sequência de falhas, não um por tentativa. Pausado, sincroniza os pedidos para acompanhamento sem reservá-los nem enviá-los.
4. Antes da submissão, reconfere a origem, o canal, a janela, as restrições do piloto e o arquivo. Persiste a reserva local e solicita `/submit` com protocolo 2. Somente uma autorização final positiva permite chamar o provedor; sua resposta perdida não é repetida automaticamente.
5. Webhooks existentes atualizam aceite, entrega, leitura ou falha no atendimento; o consumidor devolve esses estados à ponte. Um recibo atrasado não regride entrega ou leitura.

| Estado | O que significa |
| --- | --- |
| Na fila | Pedido recebido; ainda não submetido |
| Aguardando configuração | Falta modelo, correspondência do texto, SMTP ou endereço público; reavaliado enquanto válido |
| Em processamento ou enviando | Reservado para processamento; ainda sem resultado final |
| Aceito pelo provedor | Submissão aceita; entrega ainda não confirmada |
| Entregue ou lido | Comprovado pelo webhook do provedor |
| Requer atenção | Origem inválida, solicitação vencida ou outra restrição |
| Falhou | Recusa conhecida do provedor |
| Resultado incerto | Submissão possivelmente aceita; não reenviar automaticamente |

Falha, resultado incerto e solicitação já enviada não possuem botão de reenvio automático. Conferir o identificador no provedor antes de decidir por uma nova solicitação. Mensagens que aguardam apenas configuração continuam sendo avaliadas sem outro clique. A listagem mostra até 200 registros visíveis; a sincronização trabalha em lotes de 30, alternando pela última atualização.

Atendentes veem somente envios associados a atendimentos aos quais têm acesso. Gestão pode acompanhar a fila completa, inclusive e-mails e pedidos ainda sem atendimento associado. A listagem não entrega o corpo da mensagem nem os bytes do PDF. Arquivos usam links de obtenção temporária com validade de uma hora; preservar as chaves de proteção do CRM entre reinicializações.

Com a centralização habilitada (`CRM_CLINICAL_CENTRALIZED_CONTACTS=true`, out/2026 — antes ela vinha junto de `CRM_CLINICAL_DISPATCH_ENABLED`), os disparadores antigos de lembrete e recall do CRM deixam de gerar envios concorrentes. Pedidos de contato passam a vir dos botões e rodadas do Clínico. Sincronização de agenda e registro de respostas permanecem disponíveis. O CRM não decide conduta clínica nem transforma confirmação em comparecimento.

## Operação e homologação

Aplicar primeiro as quatro migrações da fila, incluindo `ExclusividadeEnvioCrm`, no ambiente clínico de homologação e usar a ponte do repositório Clinica, não a ponte legada embutida no CRM. Atualizar ponte e CRM juntos: o protocolo 2 é obrigatório para a submissão única. Validar a configuração com um destinatário de teste antes da ativação geral. A demonstração local em `127.0.0.1:5187` permanece isolada, sem conexão à base clínica e sem envio real.

Testes locais cobrem duplicidade, reinício após submissão incerta, falta de confirmação da ponte, arquivo original, janela encerrada, modelos de documento e texto, correção de configuração, restrições de destinatário e acesso por equipe. A interface foi incluída na verificação do navegador. Homologação com credenciais do provedor, recibos reais, SMTP e concorrência no PostgreSQL permanece pendente.

O relatório inicial `envios-clinico-crm-jev.json` foi investigado. Consulte as [correções, testes e reavaliações do Jev](revisao-jev-envios-clinicos.md): seis critérios gerais foram considerados atendidos, com divergência residual no julgamento geral de estados em relação ao diagnóstico específico. Não houve aprovação integral dos sete critérios.

Verificação final: 548 testes do CRM, 39 da ponte canônica, 101 testes clínicos selecionados e 126 testes JavaScript aprovados. A suíte clínica compilou sem erros; a verificação das migrações não encontrou alterações de modelo pendentes. A imagem `envios-clinico-preview.png` contém somente exemplos fictícios inseridos na resposta do navegador de teste, sem gravação no banco nem submissão ao provedor.
