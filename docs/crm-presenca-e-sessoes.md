# Conexão da equipe e distribuição automática

Uma preferência de disponibilidade não comprova que uma atendente está com o CRM
conectado. Cada login tem uma sessão própria, com identificador aleatório dentro
do cookie protegido. O navegador confirma a conexão logo após entrar e a cada
25 segundos. A confirmação é autenticada, exige antiforgery e usa a hora do servidor.
Leituras de sessão, equipe e atendimentos não renovam o sinal.

Para receber uma nova atribuição automática, a pessoa precisa estar disponível
manualmente, ter uma sessão com confirmação nos últimos 120 segundos, pertencer
à fila, estar dentro do expediente e ter capacidade livre. Regras de distribuição
equilibrada, destino fixo e destino do menu usam o mesmo controle na transação
de atribuição. Se ninguém atender aos critérios, a conversa fica na fila.

Sair da conta revoga aquele login imediatamente, inclusive para um cookie
anteriormente copiado. Uma requisição atrasada não recria a sessão encerrada.
Outro login independente da mesma conta pode continuar conectado. Abas que
compartilham o mesmo cookie também compartilham o login: sair numa delas encerra
a sessão usada pelas demais. Fechar uma aba não encerra outra aba desse login.
Fechar todos os navegadores ou perder a conexão deixa o sinal expirar em até
dois minutos; o painel da equipe acompanha a próxima atualização da tela.

A pausa manual fica gravada no perfil e só muda por ação da equipe. Confirmar
a conexão não desfaz a pausa, não muda a versão do perfil e não redistribui
conversas já assumidas. Assumir manualmente continua permitido pela política
de acesso/capacidade, mesmo com a distribuição pausada ou fora do expediente.

## Interface e recuperação

O botão superior mostra conexão, pausa e limite atingido. Os cartões da equipe
diferenciam Disponível, Pausado, Limite atingido e Desconectado, conservando a
identidade visual existente. O sinal continua durante diálogos, gravação e
upload, com requisições limitadas a dez segundos. Respostas de uma sessão
anterior não alteram o indicador da sessão atual. O prazo visual usa relógio
monotônico e desconta conservadoramente a latência desde o início da requisição.

Reiniciar o serviço apaga os sinais antigos antes de aceitar novas solicitações.
Um login válido pode continuar autenticado quando as chaves são persistentes,
mas só recebe novas distribuições após confirmar a conexão novamente. Restaurar
pela ferramenta `crm-backup.py restore` revoga todas as sessões da cópia, sem
descartar o aprendizado: usuários precisam entrar novamente. Copiar um banco
antigo manualmente não equivale ao procedimento de restauração protegida.

Esta atualização muda a proteção dos cookies para o contrato ReceptionSessions.v1;
sessões anteriores exigem novo login uma vez. Reverter para código anterior a
esse contrato retira a validação/revogação por sessão. Não trate tal reversão
como equivalente em segurança; confira compatibilidade e logins no ensaio.

O navegador recebe apenas ID conhecido e situação de conexão da equipe. IDs de
autenticação, IPs, cookies e horários de atividade não são devolvidos no painel.
Os registros privados de sessão continuam no banco, protegido como os demais
dados da instalação, e sessões expiradas são limpas no login/reinício.

## Verificação e limites

Os cenários isolados cobrem ausência de sinal, limite de 120 segundos, pausa,
duas sessões, logout concorrente, identidade, expiração da autenticação,
reinício com chaves persistentes, destino do menu e restauração de backup.
Os testes do navegador cobrem reconexão, latência, expiração, timeout e troca
de conta. A revisão do [Jev](presenca-recepcao-jev.json) usa somente código e
cenários fictícios, com resultados e confiança preservados.

O sinal confirma comunicação recente de um navegador; não comprova presença
física, atenção ao paciente ou horário individual de trabalho. Não configura
turnos nem transfere os atendimentos de quem saiu. Equipe real, infraestrutura
permanente, agenda clínica e entrega oficial continuam pendentes no
[plano de homologação](crm-producao-plano.md).
