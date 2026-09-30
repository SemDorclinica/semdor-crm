# Recepção da SemDor por especialidade em um único WhatsApp

O fluxo atende uma única clínica, a **SemDor**. O paciente recebe a saudação
e escolhe diretamente Tratamento para Dor, Acupuntura, Bloqueios, Infiltrações,
Endocrinologia, Psiquiatria, Geriatria, Ginecologia ou Outros. Não há uma etapa
de escolha de clínica, Mater Yang ou um agrupamento de Outras Especialidades.
O paciente também pode escrever HUMANO para falar com a recepção.

A escolha preserva a pergunta original, registra SemDor, assunto e especialidade
disponível no catálogo, e encaminha diretamente aos responsáveis da especialidade.
Há uma responsável preferencial opcional e atendentes de cobertura. Sem preferência,
o sistema escolhe a pessoa habilitada disponível com menos atendimentos abertos.
Sem responsável configurado ou disponível, fica como **Aguardando responsável**.
Bloqueios e infiltrações usam o assunto para distinguir atendimentos; não
criam automaticamente uma especialidade médica ou procedimento na agenda.
As secretárias filtram por especialidade ou serviço e escolhem um atendimento.
A disputa por uma mesma conversa tem um único vencedor. O remetente WhatsApp
e o histórico permanecem durante a transferência.

`POST /api/clinic/reception-preset` aplica o fluxo pela gestão, com versão atual.
Em Configurações / Atendimento e agenda, **Menu de especialidades SemDor**
aplica o modelo direto de nove opções e ativa `RouteBySpecialty`. Responsáveis
e cobertura existentes com o mesmo nome de serviço são preservados; opções
novas precisam de responsáveis cadastrados. Salvar pelo editor também ativa
esse modo. O editor permite revisar mensagem, especialidade, responsável e cobertura
de cada opção. Aplicar o modelo remove os agrupamentos anteriores; conversas
em andamento preservam seu histórico. A configuração da clínica real deve
ser aplicada e conferida separadamente da demonstração local.

Em **Equipe e acessos**, a gestão cadastra datas de folga e ausência no perfil.
O calendário usa Brasília. Folga, pausa, falta de conexão, expediente fechado
e limite de atendimentos impedem novas atribuições automáticas. Na ausência
da preferencial, o sistema distribui entre as pessoas de cobertura disponíveis.
O worker retoma atendimentos sem responsável quando alguém habilitado volta,
sem exigir nova mensagem do paciente. A capacidade é conferida na mesma
transação da atribuição, inclusive em lotes de pacientes aguardando.
Conversas já assumidas permanecem com a responsável; a transferência manual
continua disponível para a passagem de atendimento.

Não existe seleção de Recepção, Agendamento ou Financeiro neste encaminhamento.
Os campos legados de fila continuam no armazenamento e nas APIs para compatibilidade
com históricos e permissões existentes, e não participam da escolha automática
de responsáveis neste modo. A pessoa atribuída tem acesso ao próprio atendimento;
permissões legadas dos demais históricos são preservadas. Configurações antigas
continuam funcionando até a gestão aplicar o modelo ou salvar pelo novo editor.

O ajuste foi verificado com 599 testes do CRM e 134 testes JavaScript aprovados.
Os testes cobrem as nove escolhas, webhook duplicado, folga, pausa, desconexão,
capacidade, distribuição equilibrada, reconexão, preservação do atendimento
em andamento e acesso do responsável. As capturas mostram a interface local;
nenhum responsável ou dia de folga foi inventado e salvo para a equipe real.

![Menu único de especialidades SemDor](ui/menu-especialidades-semdor.png)

![Cadastro de folgas e ausências](ui/folgas-equipe.png)

Links diretos e os botões voltar/avançar acompanham a tela selecionada.
Rascunhos de resposta e nota ficam separados por conversa, apenas na memória
da sessão. Uma leitura atrasada não pode abrir outra conversa depois de uma
nova escolha ou saída da conta. Atualizar ou fechar a página pede cuidado com
rascunhos; os textos não são guardados no armazenamento permanente do navegador.

Na demonstração visual, concluir com “Retorno necessário” criou uma tarefa
com responsável, prazo e atendimento vinculado. A conclusão não envia uma
mensagem ao paciente. Esse percurso ainda precisa ser homologado com a equipe
real e sua rotina de retornos.

## Recuperação e controle humano

O menu aceita cliques oficiais ou a opção digitada. Tokens de outra conversa
ou etapa são ignorados. Uma escolha inválida mostra uma orientação; nova
dificuldade encaminha à recepção. Alterar o menu invalida destinos anteriores.
Falha ou resultado incerto no envio libera o paciente para a equipe e não
submete a mensagem automaticamente outra vez. Um relatório posterior de falha
também libera a conversa se aquele menu ainda estiver ativo.

Assumir ou pedir HUMANO cancela automações pendentes. O controle é conferido
novamente antes da reserva de envio. Áudio ou anexo durante a escolha vai para
leitura/escuta pela recepção. Uma menção explícita a possível emergência
interrompe o menu e informa o contato fixo do
[SAMU 192](https://www.gov.br/saude/pt-br/composicao/saes/samu-192), sem geração
de IA, diagnóstico ou triagem clínica.

Os limites seguem a
[documentação oficial da Infobip](https://www.infobip.com/docs/whatsapp/message-types-and-templates/free-form-messages):
dez itens por lista, título de item de 24 caracteres e descrição de 72.
A configuração permite nove opções e reserva uma linha para voltar.
Menus têm até quatro etapas, sem ciclos, e respeitam a janela de 24 horas.

## Fila de aprendizado

O aprendizado é uma base de orientações revisadas pela equipe; não retreina os
pesos do Ollama durante as conversas. A coleta está separada do atendimento
automático. Com Jade em observação, a equipe continua respondendo e os
aprendizados aprovados na revisão ficam como rascunhos.

A associação usa a pergunta explicitamente respondida ou a última entrada
elegível pela data, antes do envio humano, dentro do mesmo atendimento.
Encerrar e reabrir não liga um lembrete da recepção à pergunta do atendimento
anterior. Mensagens fora de ordem e referências futuras não trocam essa
associação. Recibos tardios usam o ciclo da data do envio, e as referências
antigas são conferidas novamente antes da revisão. Escolhas de menu continuam
fora da associação para preservar a dúvida original daquele atendimento.

Respostas equivalentes para a mesma pergunta ficam agrupadas enquanto aguardam
revisão. A contagem registra novas respostas humanas; repetir um recibo do mesmo
envio não cria ocorrência adicional. As referências de cada origem ficam no CRM.
Só o texto ocultado e normalizado participa da comparação; isso não substitui
a conferência humana, nem avalia se duas respostas diferentes têm o mesmo sentido.

A fila oferece até 200 orientações para revisão. As próximas ficam em espera
persistente e são promovidas por ordem de chegada quando há uma revisão ou
descarte. O painel mostra a quantidade em espera. O teste com 202 orientações
distintas verificou a recuperação das duas excedentes sem publicação automática.
As listas também mostram até 200 revisões/descartes recentes; os totais completos
continuam disponíveis nos indicadores. Esta mudança não impõe uma política de
retenção ou substitui backups do banco.

## Velocidade e evidência

O processamento de menus e avisos foi separado da sincronização de agenda/recall.
A rotina anterior esperava até 15 segundos entre passagens. O processamento
atual consulta trabalhos a cada 500 ms, sem esperar uma inferência do Ollama.

No cenário completo de demonstração publicado em 29/09, entrada, submenu e
encaminhamento levaram 467, 470 e 609 ms. São medidas locais de um cenário
simulado, não SLA de entrega do WhatsApp nem teste de carga.

`ReceptionRoutingTests`, `ReceptionFlowWorkerTests` e `JadeObserverTests` cobrem
etapas, voltar, erros de escolha, alteração de configuração, tokens antigos,
prioridade humana, concorrência, transferência, limites, falhas de envio e
coleta da pergunta original. Duas sessões HTTP da demonstração disputaram
uma conversa; só uma assumiu. A resposta humana foi coletada sem publicação.

O piloto real continua restrito ao destinatário de teste. Homologar entrega
e seleção nativas pelo WhatsApp, equipe real e infraestrutura permanente
permanece parte da meta aberta.
