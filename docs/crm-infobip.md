# Registro histórico do primeiro piloto

As limitações abaixo registram a entrega inicial. Para o estado atual, consulte
[o plano de homologação](crm-producao-plano.md) e
[o fluxo da Jade e da recepção](crm-jade-e-recepcao.md).

# CRM de atendimento — primeiro piloto

## Entrega de 29/09/2026

Novo projeto `src/Clinica.Crm`, em .NET 8, com banco SQLite próprio. Não acessa o banco de pacientes e não altera os aplicativos atuais. O repositório mantém a mesma solução; o atendimento é um processo separado.

- Caixa de entrada, busca, filtros por fila e número, atendimentos próprios e encerrados.
- Assumir, responder texto, transferir para uma fila ou atendente e encerrar.
- Histórico e registro da origem e destino das transferências.
- Webhook WhatsApp no formato `MO_OTT_CONTACT`, autenticado com Basic, com deduplicação por remetente/identificador.
- Remetente separado por conversa: o mesmo contato em dois números gera atendimentos distintos.
- Envio pela API WhatsApp da Infobip, com identificador persistido antes da chamada. Aceitação pelo provedor é distinta de entrega; timeout fica inconclusivo e não dispara repetição automática.
- Relatórios de entrega/leitura via webhook, sem regressão após leitura/entrega.
- Resposta livre limitada à janela de 24 horas; modelos e visualização/envio de anexos ainda não implementados.
- Autenticação individual no piloto, cookie de duas horas, antiforgery nas alterações e limitação de tentativas de login. Demonstração usa identidade e cookie separados, só em Development e por loopback.

## Experimentar localmente

Execute `tools/iniciar-crm-demo.ps1` e abra **http://127.0.0.1:5186**.

1. Entre como **Ana • Recepção**.
2. Use **Receber mensagem de exemplo** e abra o contato.
3. Assuma e responda. A resposta fica marcada como **simulada**.
4. Transfira para **Agendamento / Bia**.
5. Saia, entre como **Bia • Agendamento**, abra **Meus atendimentos** e continue a conversa.

O banco demonstrativo fica em `%LOCALAPPDATA%/Clinica/Crm/demo/crm.db`. O botão de exemplo acrescenta uma mensagem à mesma conversa fictícia. Nenhuma credencial da Infobip é carregada no modo demonstração. A aplicação permanece aberta enquanto seu processo estiver em execução.

## Conectar o piloto real

A integração foi conectada ao piloto em 29/09/2026: CRM local em `http://127.0.0.1:5187`, listener exclusivo de webhooks em `127.0.0.1:5188` e túnel HTTPS temporário Cloudflare. O endereço e IDs das assinaturas estão no arquivo local `outputs/crm/live-connection.json` (na pasta principal Clinica, fora deste checkout). A conclusão do teste de recebimento e resposta depende da mensagem enviada pelo telefone verificado; configuração bem-sucedida não equivale a entrega de mensagem.

**Teste real concluído em 29/09/2026, às 10h36 (Brasília):** duas mensagens enviadas pelo usuário chegaram pelo webhook; a conta Recepção assumiu e enviou uma resposta pelo CRM. Os relatórios da Infobip atualizaram a resposta para entregue e depois lida. A conversa foi transferida para Agendamento; o acesso da segunda conta confirmou histórico preservado e permissão de resposta. Foi enviada somente uma resposta externa. O relatório local sem telefone/conteúdo está em `outputs/crm/infobip-test-result.json`. Os 14 testes automatizados passaram, incluindo isolamento das rotas no listener do túnel. A implantação permanente continua pendente.

Foram criadas via API as assinaturas `clinica_crm_piloto_incoming` (INBOUND_MESSAGE) e `clinica_crm_piloto_reports` (DELIVERY/SEEN), restritas ao remetente compartilhado já configurado. Ambas retornaram HTTP 201 e foram relidas pela API. O formato WhatsApp padrão é `MO_OTT_CONTACT`.

O túnel aponta exclusivamente para a porta 5188: `/`, login, leitura de conversas e demais rotas retornam 404; somente POST nos dois webhooks passa ao processamento, que continua exigindo Basic. Probes externos verificaram 404 para interface e sessão, 401 para webhook sem autenticação e 200 para relatório vazio autenticado. Nenhuma mensagem fictícia foi inserida no banco real por esses probes. A aplicação de piloto roda em Development apenas nas duas portas loopback; essa exceção de teste não autoriza servir a interface publicamente nem reutilizar esta configuração em produção.

`tools/iniciar-crm-piloto.ps1` inicia a compilação Release já preparada. As contas Recepção e Agendamento foram provisionadas com senhas aleatórias; hashes, credenciais de acesso e segredo do webhook ficam em arquivos protegidos sob `%USERPROFILE%/.codex/secrets/clinica-crm-*`. Não confundir esses arquivos com a chave da Infobip. O arquivo `clinica-crm-login.json` contém os acessos locais para o usuário.

O túnel é temporário e exige que este computador e os processos continuem ligados. Ao encerrar o piloto, remover as duas assinaturas, seus perfis e autenticações exclusivos no painel da Infobip e parar os processos do piloto/túnel. Ao reiniciar o túnel, conferir a nova URL e atualizar ambos os perfis antes de testar novamente. Não deixar assinaturas apontando para um endereço temporário desativado.

Configuração do processo, fora do Git:

| Variável | Finalidade |
|---|---|
| `CRM_DEMO=false` | Ativa autenticação individual e integração real. |
| `CRM_INFOBIP_ENV` | Caminho do arquivo externo que já contém `INFOBIP_BASE_URL`, `INFOBIP_API_KEY`, `INFOBIP_WHATSAPP_SENDER` e `INFOBIP_TEST_RECIPIENT`. |
| `CRM_AGENTS_FILE` | Arquivo JSON externo com contas `{Id,Name,PasswordHash}`; hash no formato ASP.NET Identity `PasswordHasher<Agent>`, nunca senha em texto. O provisionamento dos atendentes faz parte da ativação do piloto. |
| `CRM_WEBHOOK_PASSWORD` | Segredo exclusivo do webhook, pelo menos 24 caracteres. Usuário Basic: `crm`. |
| `CRM_DATA_DIR` | Pasta privada e persistente do SQLite. Padrão: `%LOCALAPPDATA%/Clinica/Crm/piloto`. |
| `CRM_SEND_ENABLED=true` | Habilita respostas reais; padrão desabilitado. O destino continua restrito ao `INFOBIP_TEST_RECIPIENT`. |
| `CRM_WEBHOOK_PORT=5188` | Listener exclusivo dos dois POST de webhook; o túnel de teste aponta somente para essa porta. |
| `AllowedHosts` | Host do endereço publicado. Padrão só permite `localhost` e `127.0.0.1`. |

Para dois ou três números, `INFOBIP_WHATSAPP_SENDER` aceita números separados por vírgula, só dígitos com DDI. A interface identifica cada número. A ativação de remetentes reais continua dependendo da Infobip/Meta.

### Recebimento público

1. Hospedar uma instância do CRM com HTTPS e armazenamento persistente. Configurar o host permitido e, se houver proxy, os cabeçalhos encaminhados exclusivamente de proxies confiáveis. Development não deve ser utilizado como atalho para expor a demonstração.
2. Na Infobip, criar um perfil de notificação com Basic (`crm` + segredo exclusivo) para `https://HOST/webhooks/infobip/incoming`, evento WhatsApp de mensagem recebida, formato `MO_OTT_CONTACT`.
3. Aplicar a assinatura ao recurso/keyword do remetente compartilhado. Um encaminhamento antigo por recurso pode sobrepor a assinatura; conferir no painel.
4. Configurar relatórios de entrega/leitura para `https://HOST/webhooks/infobip/reports` com a mesma autenticação. O envio não usa `notifyUrl` avulso sem proteção.
5. Do telefone pessoal verificado, enviar a palavra-chave `CONFIGURAR_FORA_DO_REPOSITORIO` ao WhatsApp compartilhado fornecido pela Infobip. Confirmar a entrada no CRM antes de habilitar a primeira resposta real.
6. Validar recebimento, resposta e relatórios no provedor. Confirmar os limites da conta de teste antes de ampliar destinos.

**Limites do piloto:** uma instância por banco, com trava de processo; todos os atendentes cadastrados podem consultar as filas. Só o responsável pode responder, transferir ou encerrar. Antes de usar com pacientes: integrar contas/perfis reais, definir retenção e backup, paginação do histórico e observabilidade. SQLite não está criptografado pela aplicação; proteger pasta, disco e backups. Não há integração com prontuário, agenda, Instagram, Messenger, SMS ou automação de respostas nesta etapa. *(Registro histórico do piloto. Agenda, recall e SMS foram integrados depois — ver [SMS, retornos e captação](crm-sms-retornos-e-captacao.md).)*

## Validação

`dotnet test tests/Clinica.Crm.Tests/Clinica.Crm.Tests.csproj`

Testes de regras e HTTP verificam: isolamento por número, mensagens repetidas, concorrência na atribuição, transferência/histórico, bloqueio do atendente anterior, identificação de envios repetidos, janela de 24 horas, timeout, recuperação após interrupção, ordenação de relatórios, Basic, login, antiforgery e bloqueio de envios reais no piloto desabilitado. Usam banco temporário e transporte falso; não chamam a Infobip.

Verificação no navegador: mensagem fictícia → Ana assume/responde → transfere para Agendamento/Bia → Bia entra, vê histórico e responde. Não equivale a teste ponta a ponta com WhatsApp.

## Jev

Consulta real à TypeSafe com o modelo `jev-1.13.0`, enviando somente fontes do novo módulo e perguntas delimitadas. O primeiro retorno sinalizou a transferência com confiança baixa (0,28). A revisão local levou a explicitar origem e destino na auditoria; um teste executável valida esse registro. Demais julgamentos não substituem testes. A revisão final e hashes dos arquivos estão em `crm-jev.json`.

Reexecutar: `python tools/revisar-crm-jev.py --key-file CAMINHO_EXTERNO`. A chave não entra no pedido, relatório ou repositório; é usada no cabeçalho de autenticação.

## Referências do provedor

- [Mensagens recebidas](https://www.infobip.com/docs/whatsapp/message-types-and-templates/inbound-messages)
- [Formato do webhook e identificação do contato](https://www.infobip.com/docs/whatsapp/manage-integration/usernames-and-user-ids)
- [Envio WhatsApp por API](https://www.infobip.com/pt/whatsapp-business/api)
- [Autenticação de notificações](https://www.infobip.com/docs/subscriptions/manage/authentication-settings)
- [Roteamento de assinaturas](https://www.infobip.com/docs/subscriptions/inbound-messages-subscription-routing)

## Atualização de relacionamento — 29/09/2026

A interface usa as telas públicas de atendimento do SplitApp como referência de organização (https://lp.splitapp.com.br/), com marca e cores da SemDor. Continua acessível em http://127.0.0.1:5187, com atualização automática de HTML/CSS/JS em Development quando não houver rascunhos ou formulários abertos.

Funções acrescentadas:
- Reabrir uma conversa encerrada e assumir a responsabilidade, com versão e auditoria. A janela de WhatsApp continua contada da última mensagem recebida.
- Busca local no histórico da conversa e das notas; filtro e ordenação por prioridade.
- Contatos compartilhados entre números: etiquetas, origem, campanha e responsável pela carteira; filtro por carteira.
- Tarefas com descrição, prioridade, prazo, responsável, vínculo com conversa, conclusão/reabertura e filtros de atraso/hoje/7 dias.
- Respostas rápidas com {{nome}} e {{atendente}}, preenchidos ao inserir; revisão humana e envio explícito. Ctrl+Enter envia somente com o editor habilitado.
- Regras de encaminhamento por palavras-chave, fila, atendente específico ou menor carga de toda a equipe. A menor ordem válida prevalece; empate é resolvido pelo identificador. Só conversas novas ou reabertas por mensagem são encaminhadas; nenhuma resposta é enviada pela regra. Novas regras começam pausadas.
- Painel de atrasos e fila. Primeira resposta média exclui envios com falha ou incertos. Etapa do funil e situação de encerramento são campos independentes.

A equipe do piloto compartilha acesso aos contatos, tarefas, respostas e regras. Respostas, notas e mudança de etapa de uma conversa exigem que o atendente a tenha assumido. Perfis operacionais foram acrescentados na atualização profissional descrita abaixo.

Validação: 21 testes executáveis aprovados, incluindo notas, reabertura sem ampliar janela, atualização concorrente de contatos/tarefas, restauração de respostas e aplicação das regras. Fluxos de busca, prioridade, regra pausada e tarefa também conferidos no navegador, em demonstração. Revisão auxiliar Jev 1.13.0: dez garantias avaliadas; relatório em crm-jev.json. Jev recebeu somente código, sem dados das conversas ou credenciais da Infobip.

Ainda pendentes: Instagram/Messenger, disparos/campanhas, agendamento de mensagens externas, chatbot conversacional, funis configuráveis e controle de visibilidade por fila. O envio real permanece restrito ao telefone de teste. Esta atualização não representa paridade integral com o SplitApp.


## Atualização profissional — atendimento, equipe e relatórios

### Uso no localhost

O piloto continua em http://127.0.0.1:5187. A navegação lateral mantém Atendimentos, Contatos, Funil, Tarefas, Respostas, Automação, Relatórios, Equipe e Conexões. A marca SemDor, as cores dos indicadores e os estados das conversas foram preservados e reorganizados. HTML, CSS e JavaScript continuam atualizando sem build; o servidor só precisa reiniciar quando o código de integração muda.

- **Novo atendimento:** botão + na lista. Se o número e o contato já tiverem uma conversa, abre o histórico existente. Criar o atendimento não envia mensagens. Sem mensagem recebida nas últimas 24 horas, o primeiro envio exige modelo aprovado.
- **Modelos WhatsApp:** consulta os modelos do remetente na Infobip, valida novamente a aprovação no envio, solicita os campos e mostra a prévia. Nesta versão, suporta modelos de corpo textual; cabeçalhos, botões e autenticação permanecem indisponíveis no editor. Os modelos do número compartilhado de teste podem pertencer a exemplos de outras empresas: confira o conteúdo antes de usar. Não criamos ou aprovamos modelos remotos automaticamente.
- **Arquivos:** JPG/PNG até 5 MB; PDF, MP3, OGG e MP4 até 16 MB. O conteúdo é identificado no servidor. Áudio não aceita legenda. A aceitação final de codec e formato depende da Infobip. Prévia da imagem, player de áudio/vídeo e link de documento ficam no histórico. Mídia recebida é recuperada sob demanda e armazenada localmente; se já tiver expirado no provedor, a recuperação pode falhar.
- **Gravação:** até 2 minutos, após permissão de microfone dada pelo usuário. Parar prepara o áudio e permite ouvi-lo; o envio ainda exige o botão Enviar. FFmpeg converte WebM em OGG/Opus localmente. O navegador precisa oferecer MediaRecorder e acesso ao microfone.
- **Citação:** mensagens recebidas têm a ação Responder; o identificador precisa pertencer à conversa. A Infobip recebe o contexto da resposta.
- **Não lidas:** contador e filtro por atendente, persistentes no banco. Abrir a conversa visível marca as mensagens como lidas apenas no CRM. Isso não envia confirmação de leitura para o WhatsApp. Avisos internos e notificações opcionais do navegador não mostram conteúdo do paciente.
- **Equipe:** o primeiro usuário do arquivo de contas é administrador por padrão; os demais são atendentes. Administradores podem mudar os perfis e filas de distribuição. Supervisores também podem gerir regras. Atendentes podem realizar o atendimento e consultar os dados compartilhados. Nenhum perfil pode responder a uma conversa atribuída a outra pessoa. As filas do perfil orientam a distribuição automática; não restringem a leitura do histórico. A última conta administrativa não pode perder o perfil.
- **Disponibilidade:** pausa novas distribuições automáticas; preserva as conversas em andamento. Regras de menor carga só consideram atendentes disponíveis nas filas habilitadas. Se ninguém estiver elegível, a conversa fica na fila.
- **Relatórios:** período pela primeira mensagem ou criação, filtros de responsável/fila, total, conclusão, primeira resposta e tabela por atendente. Responsável e situação são os atuais, não reconstruções históricas. Exportação CSV inclui a seleção e neutraliza valores que poderiam ser interpretados como fórmulas.

### Arquivos e operação

Anexos são gravados em `media` ao lado de `crm.db`, fora do conteúdo público. Uploads exigem sessão, proteção contra requisições forjadas e responsabilidade pela conversa. A prévia exige sessão. Downloads recebidos só enviam a chave à origem HTTPS configurada da Infobip, no caminho de mídia, sem seguir redirecionamentos. A recuperação não aceita URLs arbitrárias do navegador.

Para o envio à Infobip, `CRM_PUBLIC_URL` deve apontar ao listener de webhooks. A entrega em `/media-delivery/{id}/{token}` aceita GET/HEAD somente com token criptográfico vinculado ao arquivo, com validade de uma hora. O listener 5188 continua recusando UI, login e APIs de consulta. O endereço temporário é lido de `outputs/crm/live-connection.json` quando não definido explicitamente. O túnel precisa permanecer ativo para receber mensagens e entregar anexos.

`CRM_FFMPEG` aponta ao executável local. Os iniciadores procuram o runtime em `work/vendor/ffmpeg-runtime`; o binário não integra o repositório. Para preparar o servidor: `dotnet build src/Clinica.Crm/Clinica.Crm.csproj -c Professional`. O iniciador do piloto usa essa configuração. As credenciais continuam nos arquivos externos existentes.

Foi criado um backup SQLite consistente antes da atualização, em `%LOCALAPPDATA%/Clinica/Crm/piloto/backups`. Esse backup é uma cópia pontual, não um serviço de backup periódico. Não contém arquivos anexados posteriormente.

### Validação e limites

33 testes executáveis aprovados: os anteriores, acrescidos de leitura por atendente, modelos fora da janela, idempotência de modelos/anexos, vínculo de citação, origem de download, expiração de links, proteção do último administrador, disponibilidade/filas e payloads do provedor. Também foram executados upload de imagem, prévia autenticada, conversão de WebM em OGG, upload acima de 1 MB e envio simulado, sem chamadas de envio ao provedor.

Conferidos no navegador: layout, envio de modelo com campos, imagem e áudio no histórico, resposta com citação e relatórios. A consulta real do catálogo Infobip retornou HTTP 200, com 22 modelos, dos quais quatro sem cabeçalho/botões e aprovados. O teste real de texto anterior continua preservado como lido no histórico. Os novos formatos não foram enviados a um telefone real nesta atualização.

Jev 1.13.0 foi usado como revisão auxiliar de 14 garantias, com código e sem dados de pacientes. Os resultados e hashes estão em `crm-jev.json`.

Continua sendo um piloto local com remetente compartilhado e envio restrito ao destinatário verificado. Não equivale à operação de produção ou à paridade completa com SplitApp. Permanecem pendentes: números próprios definitivos, Instagram/Messenger, editor de modelos avançados, agendamento de mensagens/campanhas, chatbot, funis/campos configuráveis, provisionamento de contas pela interface, visibilidade de dados por equipe, paginação de históricos, hospedagem estável e backups/restauração operacionais. O aplicativo desktop segue adiado para manter o acompanhamento no localhost.
