# Diagnóstico e disponibilidade da recepção

**Operação → Saúde da operação** mostra checagens do CRM, alertas e referências
de falhas. A aparência segue os componentes existentes. Administradores e
supervisores podem consultar o relatório; atendentes não recebem esse endpoint.
O estado local não comprova entrega no WhatsApp nem homologação da VPS.

## Checagens e limites

| Checagem | Evidência | Limite |
|---|---|---|
| Banco | Abre o arquivo existente e consulta tabelas necessárias | Leitura; não comprova escrita, espaço disponível ou integridade completa |
| Recepção | Início e conclusão de ciclos da rotina de envio | Ausência de atividade por mais de 20 segundos pede conferência |
| WhatsApp | Perfil e política de envio da instalação | Não consulta saldo, registro de remetente, modelos ou entrega na Infobip |
| Agenda | Configuração válida, snapshot com até cinco minutos e rotina recente | Não consulta a clínica ao abrir o diagnóstico; rotina com ciclo acima de três minutos pede conferência |
| Jade | Modo armazenado e estado da coleta de aprendizado | Não chama Ollama nem publica conhecimentos |

O pulso registra ciclos reais: começo, conclusão, falha, recuperação e parada.
Um ciclo preso não renova seu próprio horário. A checagem do banco usa modo
ReadWrite **sem Create**, transação de leitura e espera de lock de um segundo.
Um arquivo ausente não é substituído por um banco vazio. Corrupção/esquema
ausente resultam em indisponibilidade, sem devolver caminho ou texto do erro.
A abertura pode produzir arquivos auxiliares normais do SQLite; não altera
registros do CRM. Use o [backup verificado](crm-backup-e-recuperacao.md) para
conferir integridade completa e ensaiar recuperação.

## Endpoints para monitoramento

- `GET /health`: HTTP 200 com `{"status":"ok"}` significa processo respondendo.
- `GET /health/ready`: HTTP 200 com `{"status":"ready"}` exige banco legível com
  tabelas esperadas e ciclo de recepção recente; caso contrário, HTTP 503 com
  `{"status":"unavailable"}`.
- `GET /api/operations/health`: diagnóstico detalhado, autenticado e limitado
  à gestão. Os mesmos dados são incorporados ao painel de operação.

As checagens públicas não retornam versões, perfil, caminhos, contas, falhas,
filas ou referências. O listener dedicado configurado em `CRM_WEBHOOK_PORT`
continua recusando esses endpoints. Na produção, HTTPS e os proxies explícitos
do [perfil de produção](crm-perfil-producao.md) continuam obrigatórios.

Ao instalar um monitor, use período moderado, tolerância de início e falhas
consecutivas. Disponibilidade não deve disparar repetição de mensagens ou
troca automática de banco. Antes de reiniciar, confira envios em andamento e
incertezas. O monitor permanente e seus avisos externos ainda precisam ser
instalados e ensaiados com a infraestrutura real.

A separação entre vida do processo e disponibilidade segue a documentação de
[checagens de saúde do ASP.NET Core](https://learn.microsoft.com/en-sg/aspnet/core/host-and-deploy/health-checks?view=aspnetcore-8.0).
Os endpoints deste projeto são próprios, com o escopo descrito acima.

## Alertas

Os avisos mostram contagens e orientação de conferência, sem disparar ações:

- Mensagens incertas, trabalhos incertos sem mensagem correspondente e envios
  ainda em `sending` após 45 segundos. A mensagem registrada e seu trabalho
  associado são contados uma vez nesse aviso.
- Mensagens com falha em atendimentos ainda abertos. Ao concluir o atendimento,
  a falha histórica continua no consumo, mas sai desse alerta de atendimento.
- Trabalhos de recepção aguardando processamento há mais de dois minutos.
- Atualizações da agenda com resultado bloqueado ou incerto.
- Aprendizados na espera persistente porque a fila de revisão está ocupada.
- Falhas inesperadas recentes em solicitações da aplicação.

Para investigar um envio, confira conversa, identificador e estado na Infobip.
Não confunda aceitação pelo provedor com entrega confirmada. O painel não
marca mensagens entregues, não altera trabalhos nem executa novo envio.

## Referências de erros

Uma exceção inesperada antes de começar a resposta recebe HTTP 500, mensagem
genérica e código GUID gerado pelo servidor. O código aparece no corpo e no
header `X-CRM-Error-Id`; um valor enviado pelo cliente não é usado. O registro
da aplicação usa `EventId=2001` e somente a referência, sem passar a exceção,
texto, query, telefone ou credencial ao logger. Os headers de segurança são
mantidos. Se a resposta já começou, a conexão é interrompida sem escrever um
segundo corpo. Cancelamento da requisição não vira falha inesperada.

Em **Códigos de falhas recentes**, a gestão vê referência, área normalizada e
horário. O histórico do processo retém até 50 ocorrências por 30 minutos e é
reiniciado com o serviço. Dados não são gravados como mensagens ou enviados
ao Jev. Logs persistentes e retenção externa ainda precisam de implantação;
a configuração do host também deve controlar logs de outros componentes.

Enquanto o banco/perfil da equipe estiver indisponível, o diagnóstico privado
pode não ser acessível, pois a autorização continua dependendo da equipe
persistida. O endpoint público de disponibilidade permite detectar esse estado.

## Validação desta etapa

17 testes específicos usam banco, mensagens, caminhos e erros fictícios.
Cobrem banco ausente/corrompido, esquema removido, pulso preso/falha/recuperação,
parada de worker real sem envio, agenda antiga/futura, autorização, contagem
sem duplicidade, alertas e códigos sem dados privados. A suíte inclui ensaio
de uma conversa retida e 100 adicionais: aguarda persistência do resultado
das mensagens e trabalhos, com o mesmo prazo de 12 segundos e sem reenvio.

O [relatório do Jev](diagnostico-operacional-jev.json) registra código, critérios
e hashes. Os 13 critérios receberam `atende`, com confiança variável e menor
em banco/privacidade. Essa revisão auxilia a inspeção; testes e observação do
estado implantado são necessários. A validação não encerra o
[plano de homologação](crm-producao-plano.md).
