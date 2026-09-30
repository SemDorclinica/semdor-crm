# Contexto da recepção separado por paciente

Um telefone pode estar associado a mais de uma pessoa no sistema da clínica.
O contexto do atendimento reúne os nomes e IDs encontrados na agenda e no recall
para esse telefone. Com mais de um paciente, a equipe precisa selecionar uma
pessoa antes de consultar seus horários, retornos e histórico da integração.
Uma pessoa presente apenas no recall também participa dessa seleção.

A seleção vale somente enquanto o painel está aberto. Atualizar conserva a
escolha; fechar descarta. Não grava uma identificação verificada, não muda o
contato, responsável ou especialidade e não modifica a agenda. A equipe deve
confirmar com quem está falando. Com apenas um paciente associado, os registros
continuam visíveis e a orientação para confirmar o nome permanece.

`GET /api/conversations/{id}/clinic-context?patientId=...` valida o paciente entre
os registros do telefone atual. IDs de outro telefone ou que deixaram de estar
associados são recusados. A sessão e o perfil de fila continuam obrigatórios,
inclusive depois de alterar as permissões de uma conta já conectada. Tarefas
continuam vinculadas ao atendimento e acessíveis conforme a conta, separadas
dos registros individuais. Atividade sem atribuição explícita a um paciente
fica fora do histórico individual.

Conversa, agenda, recall, configurações e trabalhos da integração são lidos na
mesma transação SQLite. Uma alteração atômica dessas fontes não produz uma
mistura de versões na leitura. Fontes sincronizadas separadamente pela ponte
ainda podem ter datas diferentes; o painel conserva os indicadores de idade
de cada fonte para a equipe conferir.

As respostas ao navegador projetam apenas os campos usados pela recepção.
Revisões internas da ponte não saem pela agenda geral nem pelo contexto.
O contexto também não inclui telefone repetido, chave de recall, caso clínico
ou consentimento bruto. A agenda geral conserva telefone para abrir uma conversa.
Os contratos privados permanecem no servidor para verificar comandos e mudanças
na clínica. Esta etapa não acrescenta acesso a prontuários, diagnósticos ou
prescrições, nem redefine as permissões existentes da agenda geral.

Os botões de acompanhamento preparam um rascunho de tarefa. Consultar e selecionar
não enviam mensagens, alteram agendamentos ou publicam aprendizado. Respostas
atrasadas e erros não restauram registros do paciente anteriormente selecionado.

Validação com duas pessoas fictícias no mesmo telefone: seleção, pessoa só no
recall, IDs inválidos e de outro telefone, acesso revogado na sessão, mudança do
telefone na fonte, histórico atribuído, projeções mínimas e leitura concorrente.
A revisão do Jev usa código e cenários fictícios, registrada em
`docs/contexto-paciente-jev.json`. Homologação com a equipe, integração real e
infraestrutura permanente continua pendente. Jade permanece em observação.
