# Plano de evolução e homologação do CRM

Estado em 30/09/2026: **meta aberta; não homologado para produção**.
A identidade visual aprovada é preservada. O objetivo é servir à recepção
em um único WhatsApp com contas individuais. Não inclui marketing.

O referencial é o fluxo mostrado nas imagens do Splitapp e as funções públicas
de atendimento, filas, equipe e acompanhamento do
[SplitAPP](https://www.splitapp.com.br/). Não há acesso à implementação interna
nem teste comparativo de carga. Equivalência ampla não pode ser declarada
apenas pela semelhança das telas ou por testes unitários.

## Critérios e situação

| Área | Critério para aceitação | Estado / evidência |
|---|---|---|
| Jade | Observação, sem envio gerado por IA | Implementado; teste sem cliente HTTP |
| Base anterior | Zero conhecimentos/exemplos ativos | Aplicado em demo e piloto; histórico arquivado |
| Aprendizado | Resposta humana elegível, revisão, rascunho e auditoria | Implementado; associação por ciclo/data corrigida, 10 regressões e revisão do Jev; demonstração completa |
| Fila de aprendizado | Agrupar respostas equivalentes, manter espera persistente e recibos idempotentes | Testes com 202 orientações e duplicidade; demonstração agrupou duas respostas em uma sugestão |
| Privacidade | Referências, ocultação auxiliar, nenhuma publicação automática | Implementado; revisão humana obrigatória |
| Primeiro contato | Três clínicas, mensagem breve, sem aviso de teste ou CTA repetido | Aplicado; demonstração publicada |
| Especialidades | Submenus, voltar e destinos editáveis | Implementado; testes de grafo e editor |
| Controle humano | HUMANO e tomada interrompem o menu | Testado no domínio; entrega nativa pendente |
| Um número / atendentes | Um vencedor, autoria e transferência com contexto | Duas sessões demo testadas; gestão pode reorganizar conversas de outra pessoa, com contexto obrigatório e capacidade/versão conferidas. Painel identifica responsáveis sem conexão recente; equipe real pendente |
| Filtros | Clínica, assunto, fila e responsável | Busca e filtros validados na demonstração; avanço e contadores corrigidos para respeitar a seleção, 19 regressões e revisão do Jev; equipe real pendente |
| Navegação e rascunhos | Link direto, voltar/avançar e preservação do texto ao mudar de tela | Corrigido; testes de navegação concorrente e validação visual com resposta/nota separadas |
| Velocidade | Menu independente do modelo e da agenda | 207–525 ms no último percurso local; entrega no WhatsApp pendente |
| Duplicidade | Recebimento e reserva idempotentes; sem repetir envio incerto | Testes existentes e novos; sem garantia universal de igualdade semântica |
| Provedor | Aceito/entregue/lido/falho/incerto coerentes | Testado; confirmação oficial no WhatsApp pendente |
| Anexos / áudio | Permissões, arquivos, envio, leitura e gravação | Sessão/controle e conversão corrigidos; WebM/MP4/OGG sintéticos, upload 2 MB, rascunho M4A e download parcial validados localmente; microfone/dispositivos e entrega real pendentes |
| Respostas rápidas / modelos | Editor, aprovação do provedor e janela de 24h | Busca/inserção de resposta rápida com texto preservado validadas na demonstração; modelos testados; homologação real pendente |
| Conclusão e retornos | Resultado obrigatório e próximo passo com prazo | Percurso visual concluído: retorno fictício criou tarefa com prazo, responsável e conversa; equipe real pendente |
| Agenda | Sincronizar, confirmar, remarcar, cancelar e reconciliar | Ponte e testes existentes; ambiente real pendente |
| Contexto do paciente | Histórico com acesso permitido e sem diagnóstico automático | Separação por paciente em telefone compartilhado, leitura consistente, acesso por fila e projeções administrativas implementados; 20 regressões e revisão do Jev. Uso pela equipe e integração real pendentes |
| Operação e qualidade | Espera, autoria, pendências e avaliação com evidência humana | Ciclos, espera registrada e autoria corrigidos; filtros em Brasília, amostra explícita e CSV consistente. Expediente configurável, avisos e capacidade testados com dados fictícios; medição em expediente com revisões e amostra conhecida implementada; cadastro real, metas/turnos e equipe real pendentes |
| Equipe | Contas individuais, disponibilidade, perfis e filas | Limites transacionais, proteção do último administrador e sessão com conexão recente implementados. Logout revoga o login, pausa manual permanece e distribuição exige sinal de até 120 segundos; testes isolados e revisão do Jev. Equipe real e turnos individuais pendentes |
| Retomada | Reinício sem repetir mensagens; incertezas visíveis | Testado; ampliar falhas durante envio e restauração |
| Escala | Conversas simultâneas com diferentes atrasos do provedor | Isolamento implementado; ensaio sintético com um envio retido e 100 conversas adicionais, limite de concorrência e envio único; carga da infraestrutura real pendente |
| Operação contínua | Host permanente, HTTPS, webhook estável | Piloto local; infraestrutura permanente pendente |
| Perfil de produção | Um remetente, vários pacientes, HTTPS explícito, chaves persistentes e Jade observadora | Implementado; 45 testes sintéticos específicos, revisão do Jev; instalação atual continua em piloto |
| Recuperação | Backup consistente e restauração de banco/anexos ensaiada | Ferramenta e ensaio local entregues: banco online, aprendizado, documento, integridade e suspensão de ações antigas; retenção externa/VPS e retomada real pendentes |
| Observabilidade | Saúde sem dados privados, alertas e diagnóstico por identificador | Checagem de disponibilidade, painel e referências de erro implementados; 17 testes específicos, revisão do Jev; monitor/avisos externos e retenção de logs na VPS pendentes |
| Implantação | Segredos externos, reversão, isolamento da IA e atualização confiável | Pacote/reserva/backup e reversão só de código implementados; 34 testes específicos e ensaio Windows com binário real; serviço/HTTPS/VPS e isolamento permanente pendentes |
| Homologação | Percursos completos, falhas e evidências atuais | Em construção; revisão do Jev não substitui essa etapa |

## Ordem de execução

1. Entregue: Jade observadora, retirada da base, aprendizado revisável,
   menu por clínica/especialidade, filtros e rotina rápida.
2. Em andamento: navegação, rascunhos e conclusão com tarefa de retorno validados.
   Transferência com contexto e anexos/áudio validados em demonstração.
   Busca, filtros e inserção de resposta rápida validados; avanço da fila corrigido.
   Indicadores por ciclo e autoria, espera registrada e relatório/CSV corrigidos.
   Capacidade e expediente configurável implementados; continuar com cadastro real,
   medição em expediente entregue; contexto de telefone compartilhado separado por paciente,
   com campos internos fora da resposta ao navegador. Sessões conectadas e revogação
   ao sair implementadas; distribuição exige sinal recente sem desfazer pausa manual.
   Recuperação pela gestão de atendimentos assumidos entregue, com painel de
   responsáveis desconectados e passagem documentada, sem transferência automática.
   Continuar com metas reais, turnos/equipe,
   modelos/entrega oficial e dispositivos reais.
3. Robustez: fila de aprendizado ampliada e concorrência entre conversas validadas.
   Backup e restauração isolada com anexos ensaiados; continuar com reconciliação
   de falhas e operação externa das cópias. Diagnóstico local, alertas e códigos
   de erro implementados; continuar com monitor e avisos externos na instalação.
4. Instalação: perfil de produção com Jade observadora e chaves persistentes
   implementado e testado de forma sintética. Pacote isolado/reversível e ensaio
   de atualização entregues. Continuar com serviço, HTTPS/webhook permanente,
   isolamento do Ollama, equipe real e comprovação da entrega oficial.

Jev revisa código e cenários sintéticos. Mensagens de pacientes, credenciais
e prontuários não entram nesses pedidos. Achados são examinados com código
e testes, não convertidos automaticamente em aprovação. A meta só se encerra
depois de resolver os critérios pendentes com evidência do estado implantado.
