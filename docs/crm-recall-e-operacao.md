# Recall, remarcação e operação

## Uso no CRM

> **Fase 3 Recepção×CRM (23/10/2026).** O recall convida **só quem está na fila de recall da clínica** (o Acompanhamento do Clinica, tipo Recall), **só quem autorizou mensagens** (consentimento `ComunicacaoEMarketing` vigente no Clinica, colhido no termo do BSV ou no termo LGPD) e **só a partir dos dias do Gerente** ("Recall: dias sem vir", que a ponte devolve em `InactivityDays`). As três buscas próprias do CRM (sem retorno, sem BSV, sem acupuntura) e as regras com dias por tipo saíram: eram uma segunda definição de "quem sumiu". Aqui ficam o canal, o modelo, a janela de horário, o limite diário e o intervalo entre contatos. Mapa e comparação: `Clinica/docs/fase3-recepcao-crm.md`.

Abra **Recall** como administrador ou supervisor. A lista é a fila de recall da clínica. O piloto foi configurado inicialmente com intervalo de 30 dias entre contatos, até 20 mensagens por dia, de segunda a sexta, das 9h às 18h de Brasília. A rotina geral permanece pausada.

Os acompanhamentos conservam a modalidade exata do sistema. Só atendimentos com realização registrada e sem estorno contam como retorno.

A prévia informa por que cada paciente está aguardando: sem autorização de mensagem, fora da fila de recall da clínica, ainda sem os dias do Gerente, telefone ausente ou compartilhado, agendamento futuro, sessão posterior ao recall, encerramento, espera do plano, próxima data combinada, contato recente, pedido para parar ou restrição do piloto. A configuração geral pausada permite consultar a prévia sem enviar.

As datas e o consentimento são consultados novamente antes do envio. O mesmo telefone recebe no máximo uma mensagem por rodada, mesmo correspondendo a várias regras. Um envio incerto impede nova tentativa automática, inclusive após reinício e após o intervalo de contatos. Relatórios de entrega e leitura atualizam também o histórico da automação.

## Mensagem de recall

Modelo sugerido `recall_semdor`, idioma `pt_BR`, um parâmetro (primeiro nome):

> Olá, {{1}}! Aqui é da Clínica SemDor. Gostaria de conversar com nossa equipe sobre um novo agendamento? Responda por aqui e ajudaremos você. Para não receber novos convites, responda PARAR.

O modelo precisa existir e estar aprovado no catálogo do remetente Infobip. O CRM valida texto simples, um parâmetro e a instrução PARAR. A categoria e a cobrança são determinadas pelo modelo aprovado e pelo contrato da Infobip; recall não deve ser orçado automaticamente como mensagem utilitária.

`PARAR`, `SAIR` e `CANCELAR RECALL` suspendem os recalls automáticos para aquele telefone neste CRM e, desde a fase 3, **revogam também a autorização de mensagens no Clinica** (`consent-optout` → `POST /crm/v1/consent/optout`), em toda ficha com aquele telefone — um PARAR só, as duas pontas concordam. O registro na clínica não manda mensagem e, se a ponte estiver fora, fica "bloqueado" para a gestão repetir em Automação. Uma resposta ao recall é registrada, preserva o responsável existente e encaminha à fila Agendamento quando não há responsável. O mesmo ciclo não é retomado automaticamente depois de uma resposta.

Quando a Infobip aceita o envio, o CRM registra a ação em ContatosCampanha. Se a origem foi um acompanhamento existente, acrescenta também um ContatoAcompanhamento. Preserva etapa, responsável, versão e contatos anteriores. Aceite de envio não comprova entrega. Falha na gravação desse histórico permite repetir somente a sincronização, sem reenviar WhatsApp.

## Confirmação e remarcação

O lembrete suporta modelo de texto com três parâmetros: primeiro nome, data/horário e instruções com o código. Também aceita três botões de resposta rápida, exatamente **Confirmar**, **Remarcar**, **Cancelar**, nessa ordem. Os parâmetros dos botões carregam o comando com o código de 12 caracteres, vinculado ao lembrete e à conversa. O editor manual mantém os modelos com botões reservados à automação da agenda.

`CONFIRMAR código` registra intenção de comparecer, sem confirmar presença ou gerar atendimento. `CANCELAR código` reutiliza a regra da agenda para um horário futuro não iniciado e sem atendimento vinculado. `REMARCAR código` cria um pedido para a equipe e mantém o horário original. Nenhuma consulta é cancelada por ausência de resposta.

Na tela **Operação**, a gestão abre a conversa do pedido, combina a alteração, efetua a remarcação no sistema da clínica e registra o resultado. O CRM não escolhe nem reserva um novo horário automaticamente.

## Espera e consumo

**Operação** mostra conversas abertas com pelo menos 15 minutos sem resposta humana. Conta desde a primeira mensagem que ainda não recebeu resposta após a última resposta humana aceita. Mensagens automáticas não encerram essa espera.

O consumo mensal usa o mês de Brasília e separa recebidas, respostas livres, templates, falhas e resultados incertos. Sem tarifas cadastradas, não exibe custo zero como estimativa. A gestão informa moeda, tarifas médias, custo fixo e origem dos valores. O cálculo exclui simulações, falhas e resultados incertos; não reproduz descontos, faixas, franquias, impostos ou a fatura do provedor.

## Integração instalada

Em 29/09/2026, a ponte privada foi atualizada no servidor existente. A leitura retornou 182 acompanhamentos de recall, 256 registros de retorno geral, 65 de BSV e 111 de acupuntura. Essas listas se sobrepõem; não representam 614 pacientes distintos. Os 182 acompanhamentos pertenciam a 162 pacientes.

- Serviço: `clinica-crm-bridge.service`, somente loopback e chave própria.
- Acesso adicional: leitura dos campos de modalidade/data/realização/estorno em Atendimentos; leitura de Acompanhamentos e Consentimentos; leitura/inclusão em ContatosAcompanhamento e uso da respectiva sequência.
- Nenhuma migration clínica, alteração de consulta ou envio real foi realizado na instalação.
- O serviço principal da clínica permaneceu ativo. O instalador preserva a release anterior para recuo binário.
- O CRM local passou a executar a cópia deste repositório, na porta 5187. O script do piloto usa a compilação `RecallReady`.

## Validação e pendências de ativação

Foram executados testes locais do CRM e da ponte, além de validação em banco PostgreSQL temporário com dados fictícios. A validação PostgreSQL cobriu separação das modalidades, gravação idempotente do histórico, bloqueio por agenda futura, confirmação sem presença e cancelamento idempotente. O banco temporário foi removido ao final. A consulta real autenticada passou e a mesma consulta sem chave retornou 401. As contagens das tabelas clínicas ficaram iguais antes e depois.

Jev revisou somente código-fonte. A revisão inicialmente sinalizou incerteza no tratamento de timeout; a garantia foi conferida com testes de reinício, intervalo vencido e ausência de reenvio. A revisão completa e seus graus de confiança estão em `crm-recall-jev.json`; não substituem os testes.

Antes de ativar para pacientes: aprovar os modelos em português no remetente correto, concluir a passagem do número compartilhado de teste para um remetente de produção e retirar a restrição de destinatário em uma entrega específica. Enquanto o CRM continuar local, a rotina depende deste computador e do túnel estarem ligados. Hospedagem contínua não foi ativada nesta entrega.

Referências de implementação: [modelos Infobip](https://www.infobip.com/docs/tutorials/send-whatsapp-template-messages) e [respostas de botões](https://www.infobip.com/developers/blog/how-to-send-a-whatsapp-message-with-interactive-buttons-with-python-and-infobip).
