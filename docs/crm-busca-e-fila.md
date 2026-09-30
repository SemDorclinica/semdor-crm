# Busca e avanço da recepção

Atendimentos, contatos, busca global e respostas rápidas aceitam palavras em
qualquer ordem, ignorando caixa e acentos. Todos os termos precisam corresponder.
Atendimentos e contatos aceitam telefone com DDI, DDD, espaços, parênteses e
hífen. A comparação numérica usa o campo de telefone; não converte palavras
misturadas com números em telefone. A busca global inclui clínica, especialidade
e responsável no atendimento. Tudo usa registros já autorizados/carregados;
não amplia permissões nem consulta pacientes por outro caminho.

“Próximo da fila” usa a mesma seleção da lista: busca, clínica, assunto, fila,
número, prioridade, não lidas, necessidade de resposta e aba atual. Escolhe a
conversa sem responsável com maior espera dentro dessa seleção; a ordenação
visual não muda esse critério. Exclui conversa atual, encerradas, menus em
andamento e IA atendendo. A busca e os filtros permanecem ao abrir. Se não há
conversa elegível, o botão fica desabilitado. Nas abas Meus e Encerrados, ele
não abre uma conversa da fila de fora da seleção. Abrir não assume atendimento
nem envia mensagem; a disputa de autoria continua sendo resolvida no servidor.

Os contadores “Sem resposta” e “Acima de 15 min” seguem essa seleção, sem
incluir outra clínica/fila fora dos filtros. Ignoram apenas o próprio filtro
de necessidade de resposta, para manter as contagens ao alternar esses botões.

O problema anterior foi reproduzido no navegador: mesmo com uma busca sem
resultados, o botão abria Marina, exemplo fictício, e apagava a busca. O avanço
agora preserva a seleção. O rascunho continua separado por conversa em memória
da sessão e volta quando a atendente retorna, pelo mecanismo existente.

## Evidência desta etapa

19 novos testes de regressão cobrem seleção, bloqueio do avanço, contadores,
números formatados, termos e preservação dos filtros. A suíte completa do
navegador tem 67 testes. O ensaio na demonstração confirmou:

- Lista vazia pela busca com próximo desabilitado.
- Busca de Marina por nome e telefone formatado e avanço mantendo a pesquisa.
- Busca de responsável/especialidade e filtros de clínica, especialidade e fila.
- Contadores da seleção sem incluir a espera de outra conversa fora dos filtros.
- Rascunho restaurado na conversa original depois de avançar.
- Busca global vazia com navegação; telefone com conversa/contato; atendente com especialidade.
- Busca de contatos por telefone formatado.
- Resposta rápida fictícia encontrada com termos em outra ordem, inserida com
  nomes preenchidos e texto anterior preservado, sem envio.

O cadastro fictício está só na demonstração, separado da base da Jade.
Nenhuma mensagem externa foi enviada, nem houve publicação de conhecimento.
O estilo e os componentes visuais permanecem. Cópias privadas verificadas
foram preservadas antes de atualizar os processos locais.

[Jev](selecao-recepcao-jev.json) avaliou oito critérios como atende e os limites
como incerto, com confiança variável (0,32 no critério amplo de rascunhos).
O ensaio visual e os testes verificam os percursos descritos;
não comprovam a aplicação inteira, equipe real ou entrega oficial. A
[meta de produção](crm-producao-plano.md) permanece aberta.
