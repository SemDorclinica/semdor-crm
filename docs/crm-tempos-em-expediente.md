# Tempo da recepção dentro do expediente

Relatórios permitem escolher **Tempo corrido** ou **Dentro do expediente**.
O tempo corrido conserva a medição anterior. Em expediente, conta apenas a
interseção entre a espera registrada da recepção e os intervalos cadastrados,
no horário de Brasília. Noite, fim de semana sem intervalo, almoço e datas
fechadas não aumentam essa medida. Segundos parciais são preservados.

Cada alteração de expediente registra uma revisão prospectiva na mesma
transação da configuração. Se o horário muda enquanto o paciente aguarda,
cada trecho usa o calendário válido naquele período. As revisões não contêm
mensagens, nomes ou telefones. Ficam em registros separados de conversa e
configuração, preservados pelo backup existente.

A cobertura começa quando esta versão observa o calendário. Não há cálculo
retroativo com os horários atuais. Histórico anterior à cobertura, espera
sem início de fila conhecido, calendário desligado ou período cuja continuidade
não pode ser provada produzem **medição desconhecida**, não zero. Zero é válido
quando há cobertura completa e a resposta aconteceu inteiramente fora dos
intervalos. A média mostra sua amostra e exclui medições desconhecidas. A tabela por
atendente separa respostas iniciais da amostra efetivamente medida.

Se uma versão antiga alterar horários sem registrar revisão, a retomada marca
conservadoramente o último período sem limite como desconhecido e abre uma
nova cobertura observada. Algumas medições antes disponíveis podem sair da
amostra; não se fabrica a data de uma alteração perdida. Revisões anteriores
a esse período permanecem disponíveis. Não usar o editor de expediente de
uma versão antiga durante reversão de código.

Na fila, os dois tempos aparecem separados quando a medição em expediente
está disponível. O filtro **Acima de 15 min em expediente** usa o valor
calculado pelo servidor; histórico desconhecido fica fora desse filtro.
O filtro de tempo corrido continua disponível. Quinze minutos são o limiar
do filtro, sem constituir um acordo de SLA com a clínica. A contagem da fila
em expediente é atualizada junto com a leitura do CRM.

CSV exporta tempo corrido da recepção, tempo desde a primeira entrada e tempo
em expediente, independentemente da opção de média. Mantém ciclos, fila,
responsabilidade, autoria da resposta, estado do envio e seleção em Brasília.
Recepção fora do horário e respostas aceitas pelo provedor não comprovam
entrega final, resolução nem presença de uma pessoa.

Validação: cenários fictícios de fronteiras, mudanças, calendário desligado,
anos completos, persistência, concorrência e edição por código antigo; API
autorizada e distinção entre zero e desconhecido; seleção, média, autoria,
CSV e filtro da fila. Revisão do Jev em `docs/indicadores-expediente-jev.json`.
Cadastro real de expediente, turnos individuais, metas da equipe e homologação
operacional continuam pendentes. Jade permanece em observação.
