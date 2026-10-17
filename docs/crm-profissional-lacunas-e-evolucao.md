# Plano de evolução profissional do SemDor CRM

**Atualização — out/2026 (SMS, retornos e captação):** o CRM ganhou o canal de SMS na mesma caixa de entrada, PARAR compartilhado entre WhatsApp e SMS, recall por SMS com reserva quando o WhatsApp falha, pedidos de retorno com tentativas e conferência na agenda, captação pelo site e indicadores por origem e campanha. Isso avança os itens de *Comunicação coordenada* (preferência única por número, origem e resultado de cada comunicação) e de *Acompanhamento até o resultado* (próxima ação, responsável, prazo e reconciliação com a agenda). Detalhes e pendências em [SMS, retornos e captação](crm-sms-retornos-e-captacao.md). Continua sem homologação em produção.

**Decisão vigente — 30/09/2026:** atendimento de IA e coleta de aprendizado suspensos; produção de IA adiada. A prioridade escolhida é **agenda e confirmações**. A ponte foi preparada no repositório principal Clinica com suas bibliotecas atuais. A validação operacional e a implantação continuam pendentes. Veja [inventário preservado, evidências e ordem de entrega](pausa-ia-e-integracao-clinica.md). Esta decisão substitui a ordem de execução e o estado da IA descritos na linha de base abaixo.

**Atualização de implementação — 30/09/2026:** o conector GPT-6 Luna foi implementado e testado com chamada real e dados fictícios. A remarcação assistida recebeu interface, contrato privado v1, validação e recuperação de comandos, com testes locais; segue desabilitada para a clínica real até homologação. Veja [entrega, evidências e limitações](teste-luna-e-remarcacao.md). Os itens históricos abaixo continuam registrando a linha de base; não equivalem à conclusão integral do plano.

Documento de referência para a direção e para quem implementará as próximas melhorias. Registra as lacunas discutidas em 30/09/2026, a ordem proposta de evolução e os critérios para considerar cada entrega concluída. O objetivo é tornar o CRM competitivo no atendimento de uma clínica, com integração suficiente para resolver pedidos do paciente dentro da conversa.

A prioridade acordada na conversa é aprofundar a integração com o Clinica antes de ampliar a autonomia da Jade. A primeira entrega funcional proposta é consultar vagas, agendar e remarcar dentro do CRM, usando as regras e os registros do sistema da clínica.

Este documento registra planejamento. Não comprova homologação, implantação nem paridade com concorrentes. Os fatos abaixo vêm do código e da documentação consultados no GitHub em 30/09/2026; não houve auditoria da instalação em funcionamento. A linha de base foi registrada antes da atualização local. Para esta implementação, o CRM foi atualizado até 714eb3c, preservando o plano. Os links remotos identificam as fontes da análise original.

## O que já existe

O SemDor CRM possui atendimento pelo WhatsApp via Infobip, contas individuais, filas, responsáveis, transferências, notas internas, tarefas, respostas rápidas, modelos de mensagens, anexos, agenda sincronizada e recall. A documentação remota também descreve capacidade por atendente, indicadores por ciclo, recuperação de atendimentos, separação de contexto por paciente e recursos de diagnóstico e recuperação.

Esses recursos devem ser aproveitados. A necessidade central é concluir os fluxos entre atendimento, agenda e acompanhamento, além de comprovar a operação contínua com a equipe real.

O [plano de homologação](https://github.com/lucaszaous-creator/semdor-crm/blob/main/docs/crm-producao-plano.md) registra a meta como aberta e o CRM como não homologado para produção. A [Jade permanece em observação](https://github.com/lucaszaous-creator/semdor-crm/blob/main/docs/ia-base-da-recepcao.md), com geração e publicação bloqueadas. Este plano não altera esse estado.

## Referências do mercado

As referências são funcionalidades publicamente documentadas pelos fornecedores. Não houve avaliação prática de desempenho, qualidade, preço ou equivalência entre produtos. Disponibilidade comercial pode variar por plano.

| Referência | Capacidade documentada | Aplicação ao SemDor CRM |
| --- | --- | --- |
| [RD Station Conversas](https://www.rdstation.com/produtos/conversas/atendimento-omnichannel/) | Atendimento compartilhado, distribuição, histórico e vários canais | Consolidar a operação das atendentes e a continuidade do atendimento |
| [Kommo](https://www.kommo.com/br/whatsapp/) | Funil, automações, resumos e sugestões de resposta com IA | Integrar próxima ação, acompanhamento e assistência à recepção |
| [Doctoralia](https://pro.doctoralia.com.br/software-agendamento/demo/clinicas-gads) | Agendamento online, agendas integradas, lembretes e lista de espera | Completar a jornada entre conversa, vaga, marcação e comparecimento |
| [Feegow](https://feegowclinic.com.br/destaques/interoperabilidade) | API e integrações com serviços de comunicação | Definir uma integração estável e evolutiva com o Clinica |

O diferencial pretendido é a profundidade da integração com a operação da SemDor. Novos canais e marketing ficam para uma decisão posterior; o plano de produção vigente concentra o escopo na recepção.

## Lacunas e critérios de conclusão

### Integração que conclui o pedido

**Evidência:** na [remarcação atual](https://github.com/lucaszaous-creator/semdor-crm/blob/main/docs/crm-recall-e-operacao.md), o CRM cria um pedido humano e conserva o horário original. A equipe efetiva a mudança no Clinica. A [ponte](https://github.com/lucaszaous-creator/semdor-crm/blob/main/src/Clinica.Crm.Bridge/Program.cs) expõe consultas de agenda e recall, registro de contato e decisões de confirmação ou cancelamento. O Clinica já possui [busca de vagas com recursos e conflitos](https://github.com/lucaszaous-creator/Clinica/blob/main/src/Clinica.Application/Servicos/BuscaDeVagasService.cs).

**Melhoria proposta:** disponibilizar busca de vagas, agendamento e remarcação no fluxo da conversa, executando as operações pelo Clinica. A busca deve informar a disponibilidade observada; a gravação precisa revalidá-la.

- [ ] Consultar vagas por profissional, duração e demais recursos exigidos pela modalidade.
- [ ] Agendar e remarcar sem redigitar o paciente no outro sistema.
- [ ] Aplicar as regras vigentes do Clinica, inclusive impactos em guias quando existentes.
- [ ] Resolver conflito de vaga sem perder conversa, rascunho ou identificação do paciente.
- [ ] Gravar autoria, atendimento de origem e resultado da operação.
- [ ] Distinguir operação concluída de mensagem aceita, entregue, falha ou incerta.
- [ ] Repetir uma solicitação interrompida sem criar consulta ou alteração duplicada.

### Identificação do paciente e do responsável

**Evidência:** o [contexto por paciente](https://github.com/lucaszaous-creator/semdor-crm/blob/main/docs/crm-contexto-por-paciente.md) separa pessoas encontradas pelo telefone na agenda e no recall. A escolha é temporária e não comprova identidade.

**Melhoria proposta:** acrescentar vínculo explícito e revisável entre contato, paciente, responsável e episódio de atendimento. Um telefone compartilhado deve permitir escolher a pessoa atendida sem misturar seus registros.

- [ ] Registrar quem está falando e de qual paciente se trata, com forma e data da conferência.
- [ ] Corrigir vínculos incorretos com histórico e permissões adequadas.
- [ ] Consultar o contexto administrativo mesmo quando o paciente não estiver na janela sincronizada da agenda ou no recall.
- [ ] Exibir consultas, solicitações, documentos pendentes e próximos passos permitidos ao perfil.
- [ ] Manter informações clínicas restritas aos perfis e finalidades adequados.

### Evolução conjunta dos sistemas

**Evidência:** o [README](https://github.com/lucaszaous-creator/semdor-crm/blob/main/README.md) informa que componentes do Clinica foram copiados do commit `d026c403ab72`. A manutenção exige conciliação das mudanças. Isso representa um risco de divergência, não um defeito atual comprovado.

**Melhoria proposta:** fazer a integração evoluir junto do Clinica, expondo uma API privada e versionada. O CRM solicita operações; o Clinica mantém a responsabilidade por agenda, regras e registros clínicos. Migrar progressivamente a ponte existente, sem reescrever os aplicativos como condição inicial.

- [ ] Definir quais dados e operações pertencem a cada sistema.
- [ ] Versionar contratos de consulta, comandos e erros.
- [ ] Detectar incompatibilidades entre versões antes de publicar uma atualização.
- [ ] Evitar regras de agendamento mantidas independentemente nos dois repositórios.
- [ ] Preservar rastreabilidade, controle de concorrência e recuperação dos comandos.

### Comunicação coordenada

**Evidência:** o [pedido PARAR](https://github.com/lucaszaous-creator/semdor-crm/blob/main/docs/crm-recall-e-operacao.md) suspende recalls no CRM, sem alterar campanhas de outros sistemas. A [documentação da agenda](https://github.com/lucaszaous-creator/semdor-crm/blob/main/docs/crm-agenda-e-menu.md) também registra uma janela entre envio e sincronização que exige cuidado com lembretes de canais diferentes.

**Melhoria proposta:** compartilhar preferências de contato por finalidade e o histórico das comunicações. Não interpretar a suspensão de recall como bloqueio indistinto de toda comunicação.

- [ ] Aplicar a preferência de contato na mesma finalidade em todos os emissores participantes.
- [ ] Conferir cancelamento, remarcação e preferência novamente antes do envio.
- [ ] Coordenar lembretes para o mesmo paciente, consulta e revisão.
- [ ] Identificar origem, finalidade, entrega e resultado de cada comunicação.
- [ ] Reconciliar registro e entrega sem repetir automaticamente mensagens de resultado incerto.

### Acompanhamento até o resultado

**Evidência:** existem tarefas, pedidos e recall. Os arquivos examinados não comprovam um acompanhamento completo de cada solicitação até agendamento, comparecimento e retorno.

**Melhoria proposta:** ligar o atendimento ao resultado registrado no Clinica. Usar eventos de alteração com reconciliação periódica para atualizar o CRM; a escolha técnica será definida na implementação.

- [ ] Manter próxima ação, responsável e prazo para cada pendência.
- [ ] Atualizar a pendência quando o pedido correspondente for efetivamente resolvido.
- [ ] Associar recall a agendamento e comparecimento, sem atribuir causalidade a qualquer consulta posterior.
- [ ] Preparar ofertas de vagas da lista de espera, respeitando critérios da clínica e reconferindo disponibilidade.
- [ ] Evitar contatos e tarefas duplicados quando a mesma informação chegar novamente.

### Operação contínua e experiência da recepção

**Evidência:** o [plano de produção](https://github.com/lucaszaous-creator/semdor-crm/blob/main/docs/crm-producao-plano.md) registra pendências de infraestrutura permanente, equipe, dispositivos e entrega real pelo provedor.

- [ ] Operar sem depender deste computador ou de um túnel iniciado manualmente.
- [ ] Comprovar envio, entrega, leitura, falha e incerteza no remetente oficial.
- [ ] Validar atendentes simultâneas, transferência e limites de capacidade.
- [ ] Preservar rascunhos, seleção e contexto durante navegação e reconexão.
- [ ] Ensaiar restauração de banco e anexos e retomada sem disparar ações antigas.
- [ ] Ter alertas externos de indisponibilidade e procedimento de recuperação.
- [ ] Avaliar com a equipe tempo para resolver pedidos, alternância de sistemas e erros de operação.

### Jade como assistência à recepção

**Evidência:** Jade permanece observadora. A base anterior foi retirada; sua publicação e geração não devem ser tratadas como disponíveis só porque um novo modelo foi contratado.

**Melhoria proposta:** após preparar fontes e avaliar exemplos, oferecer transcrição de áudio, resumo, identificação de pedidos e sugestões revisáveis. Posteriormente, permitir preparação de ações por funções autorizadas do Clinica.

- [ ] Avaliar com exemplos fictícios ou desidentificados antes do uso operacional.
- [ ] Mostrar as fontes das informações administrativas sugeridas.
- [ ] Manter a recepção no controle do envio e das alterações na primeira etapa.
- [ ] Medir correção factual, encaminhamento humano, edição necessária, latência e custo.
- [ ] Usar funções com validação no Clinica para qualquer ação; o modelo não grava diretamente no banco.
- [ ] Tratar falta de fonte, indisponibilidade e limite de consumo com passagem clara para atendimento humano.

## Sequência das entregas

| Etapa | Entrega | Evidência necessária para concluir |
| --- | --- | --- |
| 1 | Operação contínua e homologação | Percursos reais com equipe, provedor, dispositivos, falhas e recuperação |
| 2 | Identificação e agenda dentro da conversa | Agendar e remarcar no Clinica pelo CRM, com conflitos e repetição segura de comandos |
| 3 | Acompanhamento e comunicação compartilhados | Próximas ações coerentes com a clínica, preferências respeitadas e resultados reconciliados |
| 4 | Jade assistente | Sugestões avaliadas, fontes visíveis, ganho de tempo e consumo medidos |
| Posterior | Novos canais e recursos comerciais | Demanda confirmada, benefício mensurável e operação principal consolidada |

A preparação da integração pode ocorrer junto da homologação. A liberação operacional depende da comprovação dos critérios pertinentes. Prazos e responsáveis ainda serão definidos; não há cronograma ou orçamento de desenvolvimento aprovado neste documento.

## Primeiro percurso a implementar

Pedido fictício: “Não consigo ir quinta. Tem horário na sexta à tarde?”

1. A recepção identifica o paciente e a consulta correta.
2. Consulta vagas reais do Clinica sem perder a conversa.
3. Seleciona a alternativa combinada com o paciente.
4. O Clinica reconfere as regras e grava a remarcação.
5. O CRM registra o resultado e prepara a mensagem com os dados efetivamente gravados.
6. O histórico distingue sucesso da remarcação e resultado da entrega da mensagem.

O percurso deve cobrir vaga ocupada durante a escolha, alteração simultânea no Clinica, paciente com telefone compartilhado, queda de conexão após a gravação e falha do provedor após a remarcação.

## Indicadores para avaliar competitividade

Medir uma linha de base antes da entrega e comparar períodos equivalentes. Metas numéricas dependem dessa medição; não foram inventadas a partir de promessas comerciais dos concorrentes.

- Tempo entre pedido e agendamento ou remarcação concluída.
- Percentual de pedidos resolvidos sem alternar para o aplicativo Clinica.
- Pendências vencidas e pedidos sem próximo responsável.
- Proporção de pedidos de agendamento efetivamente convertidos em consultas.
- Recalls vinculados a agendamento e comparecimento, com regra de atribuição explícita.
- Falhas, duplicidades e divergências entre os sistemas.
- Tempo de primeira resposta humana em expediente, usando a definição existente do CRM.
- Aceitação e edição das sugestões da Jade; custo por atendimento assistido.

## Estimativa de consumo do GPT Sol

Referência em 30/09/2026: **GPT‑6.1 Sol (`gpt-6.1-sol`)**, o modelo recomendado nesta discussão. A [tabela oficial](https://developers.openai.com/api/docs/pricing) informa, no processamento Standard e contexto curto, US$ 2 por milhão de tokens de entrada e US$ 10 por milhão de tokens de saída. Entrada em cache tem tarifa distinta, mas não foi usado desconto de cache nos cenários abaixo.

Tokens são unidades de texto processado. Entrada inclui instruções, mensagem, histórico, fontes e resultados de ferramentas. Saída inclui resposta e raciocínio interno faturável, conforme a [documentação de raciocínio](https://developers.openai.com/api/docs/guides/reasoning). O histórico reenviado é processado novamente. As médias abaixo são hipóteses de orçamento, não medições do CRM.

**Hipótese de volume:** 5.000 mensagens recebidas que geram 5.000 respostas da IA no mês. Para fluxos com várias chamadas, os tokens da tabela representam a soma de todo o ciclo necessário a uma resposta. Não presumir que uma mensagem corresponda sempre a uma única chamada.

| Cenário hipotético | Entrada média por resposta | Saída total média por resposta | Entrada no mês | Saída no mês | Total em dólares | Reais com câmbio ilustrativo |
| --- | --- | --- | --- | --- | --- | --- |
| Enxuto | 2.000 tokens | 500 tokens | US$ 20 | US$ 25 | **US$ 45** | **R$ 247,50** |
| Intermediário | 4.000 tokens | 1.000 tokens | US$ 40 | US$ 50 | **US$ 90** | **R$ 495,00** |
| Mais contexto e raciocínio | 8.000 tokens | 2.500 tokens | US$ 80 | US$ 125 | **US$ 205** | **R$ 1.127,50** |

Conversão apenas ilustrativa de **US$ 1 = R$ 5,50**, não uma cotação consultada. Impostos, taxas e spread não estão incluídos. Estes cenários não são limites máximos nem garantia de consumo.

Fórmula sem cache: custo em dólares = número de respostas × (tokens de entrada × 2 + tokens de saída × 10) ÷ 1.000.000.

Se as 5 mil mensagens informadas somarem recebidas e enviadas, o número de respostas de IA pode ser menor. Por exemplo, 2.500 respostas com o perfil intermediário custariam US$ 45. Se forem 5 mil conversas com dez respostas de IA cada, seriam 50 mil respostas e US$ 900 no mesmo perfil. Menus determinísticos, mensagens humanas e modelos fixos não precisam chamar o modelo.

Como reserva inicial de planejamento para um uso próximo do cenário intermediário, considerar **US$ 100 a US$ 150 mensais somente para texto**, revisando após um piloto medido. Isso não cobre automaticamente o cenário mais pesado. Um limite efetivo precisa ser aplicado pela integração, com acompanhamento de consumo e continuidade por atendimento humano.

### Custos separados

O consumo acima não inclui Infobip e WhatsApp, hospedagem, banco, backups, armazenamento, transcrição de áudio, voz ao vivo, imagens, ferramentas hospedadas ou sandboxes, nem desenvolvimento e manutenção. A estimativa pressupõe integração de texto via Responses API e funções do próprio sistema, sem ferramentas pagas adicionais.

O trabalho de implantação envolve adaptar o conector de IA, selecionar contexto e fontes, registrar uso, tratar falhas, integrar a interface de revisão e validar qualidade. Expor agendamento e remarcação do Clinica é uma entrega adicional. Não há preço fechado de desenvolvimento sem dimensionar essas entregas e o responsável pela execução.

### Medição antes de assumir um orçamento recorrente

Usar uma amostra representativa e autorizada para medir tokens de entrada, cache, saída e raciocínio, chamadas por resposta, latência e taxa de aprovação humana. Projetar o consumo mensal a partir desses resultados. Começar com contexto selecionado e raciocínio ajustado à tarefa; não enviar todo o prontuário ou todo o histórico como padrão. Testar Luna em tarefas simples pode ser uma otimização posterior, desde que mantenha a qualidade necessária.


## Atualização: memória e base da Jade (30/09/2026)

No teste local, foram adicionados 16 conteúdos atuais do site oficial e 9 exemplos de atendimento. A Jade agora consulta fontes publicadas, esclarece pedidos sem encaminhar por mera ausência de palavras-chave e mantém memória da conversa além das oito mensagens recentes, com origem, correção e esquecimento. O simulador persiste por operador, restaura após reinício e protege alterações concorrentes.

A memória reúne preferências e relatos da conversa; não publica regras da clínica nem treina automaticamente o modelo. Fatos gerais novos continuam sujeitos à revisão. Site, agenda e cobertura individual são fontes distintas. A base é uma fotografia datada do site, sem sincronização agendada.

Detalhes, limites e evidências estão em [Teste do Luna e remarcação assistida](teste-luna-e-remarcacao.md). Produção, identificação de familiares em telefone compartilhado, novo agendamento automático e integração operacional completa com o Clinica continuam pendentes.
