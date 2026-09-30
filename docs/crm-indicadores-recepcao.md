# Indicadores de atendimento da recepção

Cada conclusão separa um ciclo da conversa. Reabrir mantém os ciclos antigos
e inicia um novo; uma resposta anterior não vira primeira resposta do novo
atendimento. O relatório filtra pelo início de cada ciclo em Brasília. O
início usa a primeira entrada do paciente; sem entrada, usa a primeira
mensagem ou registro disponível naquele ciclo.

O responsável é o atual nos ciclos abertos e o que concluiu nos encerrados.
A autoria da primeira resposta é independente: uma transferência não entrega
ao novo responsável o tempo de resposta da atendente anterior. A tabela mostra
separadamente atendimentos sob responsabilidade e respostas iniciais enviadas.

## Os dois tempos

O CRM registra quando o atendimento fica disponível à recepção. No fluxo de
menu, isso ocorre na escolha do destino, no pedido humano ou quando alguém
assume durante a automação. Sem menu/IA, a primeira entrada inicia a espera.
Assumir depois do encaminhamento não reinicia o relógio. Nova mensagem durante
uma espera também não reinicia esse tempo.

A primeira resposta humana precisa ter autoria e estar em aceito, entregue,
lido ou simulado. Automação, autoria ausente, envio em andamento, falha e
incerteza ficam de fora. A saída precisa acontecer depois da primeira entrada
do ciclo. O cálculo ordena pelas datas, não pela ordem de chegada dos webhooks.

A média do painel/relatório mede segundos corridos entre o último encaminhamento
registrado antes da primeira resposta e essa resposta. O CSV inclui também o
tempo total desde a primeira entrada do paciente. Recibos tardios recalculam o
ciclo da mensagem original. “Aceito” indica submissão, não entrega final.
Esses tempos não descontam expediente e não demonstram resolução do pedido.

O histórico anterior não contém todos os encaminhamentos. Sem esse registro,
o tempo da recepção fica vazio e não entra na média; o relatório mostra o
tamanho da amostra. Sem snapshot da fila no encerramento, a fila histórica
fica “Não registrada” e é excluída do filtro de fila. Não se preenche esse dado
com a fila atual depois de uma transferência.

## Persistência e evidência

Relógios e snapshots de fila/responsável ficam em linhas `service-clock` da
tabela workspace, na mesma transação das mudanças da conversa. A leitura de
conversa e relógio usa um snapshot do banco. A versão anterior pode reescrever
o JSON de Conversation sem remover essas linhas; ela não registra novos
relógios. Backup e restauração preservam a tabela workspace.

Os testes de domínio e HTTP usam dados fictícios, incluindo menu, transferência,
reabertura moderna/legada, recibo tardio, falha e histórico sem relógio. Os testes
da interface verificam Brasília em outro fuso, autoria, tamanho da amostra,
seleção comum de tela/CSV e proteção de fórmulas. Jev revisa código e cenários
sintéticos em `docs/indicadores-recepcao-jev.json`; isso não homologa a equipe,
entrega no WhatsApp, expediente, capacidade ou infraestrutura de produção.
