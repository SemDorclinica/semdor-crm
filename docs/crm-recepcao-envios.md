# Envio da recepção entre conversas

Quando uma chamada à Infobip demorava, o processamento sequencial adiava
o menu das outras conversas. `ReceptionFlowWorker` agora mantém até quatro
conversas em envio simultâneo e procura novos trabalhos a cada 500 ms ou
assim que um envio termina. A consulta seleciona o primeiro trabalho de
cada conversa para que várias mensagens de um contato não ocupem a fila.

A seleção e a reserva são transacionais. Há no máximo um envio reservado
por conversa, incluindo resposta manual, menu e lembrete. Assumir antes da
reserva continua permitido e invalida o menu; após a reserva, a equipe espera
o resultado. A versão da conversa continua protegendo a escolha de responsável.

O prazo de envio padrão é 20 segundos. A requisição HTTP recebe o token de
cancelamento. Prazo excedido, interrupção ou resposta ambígua ficam como
`uncertain`, sem nova submissão automática. O menu indisponível encaminha
à recepção. Um recibo posterior do provedor pode confirmar o resultado.
A incerteza exige conferência por identificador antes de qualquer reenvio.

Configuração opcional:

| Variável | Padrão | Limites |
|---|---|---|
| `CRM_RECEPTION_CONCURRENCY` | 4 | 1 a 16 |
| `CRM_RECEPTION_SEND_TIMEOUT_SECONDS` | 20 | 5 a 30 segundos |

O `HttpClient` da Infobip também tem prazo de 20 segundos; aumentar somente
a variável não aumenta esse limite. É permitida uma instância do aplicativo
por banco, protegida pelo bloqueio de instalação existente. A concorrência
é entre conversas dessa instância, sem distribuição entre vários servidores.

## Validação em 30/09/2026

- 228 testes do CRM passaram, incluindo 16 cenários novos de configuração,
  concorrência, cancelamento, prazo e prioridade humana.
- Ensaio sintético: um envio retido e outras 100 conversas processadas pelo
  host sem reenviar mensagens. Limite de tarefas e identificadores conferidos.
- Dois workers não reservaram duas mensagens da mesma conversa. A resposta
  manual também foi recusada durante uma seleção automática em andamento.
- Cancelamento chegou ao `HttpMessageHandler`; parada registrou incerteza e
  liberou o controle humano. Resultado tardio não provocou nova submissão.
- Revisão do Jev: [relatório](recepcao-envios-jev.json), dez critérios de código
  e cenários sintéticos. O relatório não substitui homologação em produção.

O ensaio usa SQLite local e provedor simulado. Não representa latência de
entrega no WhatsApp, capacidade da VPS ou comparação de carga com o Splitapp.
A Jade continua observadora; esta etapa não publica conhecimento nem ativa IA.
