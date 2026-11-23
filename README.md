# SemDor CRM

**O que é:** a mesa de trabalho das secretárias da clínica. Delas saem envio, marcação, remarcação, cancelamento e consulta da agenda, sem trocar de sistema. O CRM também cuida das confirmações e dos retornos e recupera pacientes. Não é ferramenta de marketing. Regras de manutenção e a régua UX · DX · CX: [CLAUDE.md](CLAUDE.md).

Envios dos botões do Clínico, PDFs e acompanhamento: [documentação da integração](docs/envios-clinico-crm.md).

Central de relacionamento da Clínica SemDor, com atendimento pelo WhatsApp pela API oficial da Meta (Cloud API), SMS pelo provedor configurado (Brevo em produção) e integração privada com a agenda da clínica.

O [plano de evolução profissional](docs/crm-profissional-lacunas-e-evolucao.md) registra as lacunas de integração com o Clinica, prioridades, critérios de conclusão e cenários de custo da IA. É planejamento, não declaração de funcionalidades implantadas.

**Prioridade atual: agenda e confirmações com o Clinica.** O atendimento de IA e a coleta de aprendizado estão suspensos por padrão; a entrada da IA em produção foi adiada. Código, base e históricos foram preservados. Veja a [decisão, inventário e próxima entrega](docs/pausa-ia-e-integracao-clinica.md). O [teste do Luna e a remarcação assistida](docs/teste-luna-e-remarcacao.md) ficam como registro histórico; remarcação real continua dependente de homologação.

## Funcionalidades

- Caixa de entrada com filas, responsáveis, transferência, histórico e notas internas.
- Transferência entre atendentes com aceite, recusa e cancelamento; contexto opcional e responsável anterior mantido até o aceite. A gestão também pode solicitar a troca. [Conversas e transferências](docs/conversas-e-transferencias.md).
- Contatos, etiquetas de especialidade, funil, tarefas e respostas rápidas.
- Perfis de administrador, supervisor e atendente.
- Conexão recente da equipe para novas distribuições, pausa manual e revogação de login ao sair. [Sessões e disponibilidade](docs/crm-presenca-e-sessoes.md).
- Auditoria humana de qualidade, com critérios, evidências das conversas e histórico das avaliações.
- Menu de atendimento por opções numeradas e encaminhamento por fila, atendente e especialidade.
- Consulta da agenda, lembrete de consulta e processamento de respostas explícitas de confirmação/cancelamento.
- Anexos e modelos aprovados na Meta; controle de duplicidade e de envios com resultado incerto.
- **Canal de SMS** na mesma caixa de entrada (Zenvia, Twilio ou API própria; desde out/2026 o CRM é o único que manda SMS): respostas, recall por SMS ou WhatsApp com SMS de reserva, PARAR único para os dois canais. [SMS, confirmações e retornos](docs/crm-sms-retornos-e-captacao.md).
- **Confirmação sem resposta vira ligação**: lembrete enviado e não respondido a 12 h do horário abre um pedido de retorno para a equipe.
- **Relacionamento**: as filas que a recepção confere todo dia, lidas do Clinica — sem vir há 15, 20 ou 30 dias, novo no BSV e consulta a renovar —, com ligar, abrir conversa e pôr na fila de ligação ([docs/crm-relacionamento.md](docs/crm-relacionamento.md)).
- **Retornos e recuperação**: pedidos de ligação ("me liga" no WhatsApp/SMS, formulário do site, telefone, campanha) com prazo, tentativas, resultado, conferência na agenda da clínica e conversão por origem e campanha.
- Recall integrado ao sistema da clínica: só a fila de recall da clínica, com os dias do Gerente e só para quem autorizou mensagens; intervalo entre contatos, limite diário, PARAR que vale nas duas pontas e histórico.
- Pedidos de remarcação assistida, botões de confirmação em modelos compatíveis e painel de espera/consumo.
- Acesso aos atendimentos e anexos por fila, com tarefas próprias e carteira de contatos para atendentes.
- Conclusão com resultado e resumo, histórico das conclusões e criação de tarefa para retornos pendentes.
- Estados de acompanhamento, lembretes de retorno, notas fixadas, filtros do histórico e indicação de colegas visualizando a conversa. O painel Minha atenção reúne convites, retornos e pendências.
- Agenda na conversa: consulta de horários, marcação com reserva temporária, remarcação e cancelamento com motivo, tudo pela ponte do Clinica. [Escopo e homologação](docs/agenda-na-conversa.md).
- IA e treinamento preservados, com atendimento suspenso: base administrativa, versões, testes, avaliação e conectores OpenAI/Ollama. [Inventário e suspensão](docs/pausa-ia-e-integracao-clinica.md).
- Aprendizado da recepção preservado, com coleta desligada. [Descrição histórica](docs/ia-base-da-recepcao.md).
- Um WhatsApp com várias atendentes, menu por clínica e especialidade, filtros e processamento separado da agenda. [Fluxo e validação](docs/crm-jade-e-recepcao.md).
- Envios independentes entre conversas, limite de concorrência e prazo com resultado incerto sem repetição automática. [Operação de envio](docs/crm-recepcao-envios.md).
- Backup online do banco/anexos, verificação de integridade e restauração isolada que suspende ações antigas. [Recuperação e ensaio](docs/crm-backup-e-recuperacao.md).
- Áudio com formatos do navegador, conversão para Opus/OGG, proteção de sessão e download com acesso por fila. [Anexos e gravação](docs/crm-anexos-e-audio.md).
- Perfil explícito de produção para um remetente, HTTPS e chaves de sessão persistentes. IA suspensa por padrão nesta versão. [Configuração anterior](docs/crm-perfil-producao.md) e [decisão vigente](docs/pausa-ia-e-integracao-clinica.md).
- Saúde da operação, disponibilidade do banco/rotina de recepção, alertas e códigos seguros de diagnóstico. [Operação e limites](docs/crm-diagnostico-operacional.md).
- Tempos corrido e em expediente, com calendário prospectivo e amostra explícita. [Medição da recepção](docs/crm-tempos-em-expediente.md).
- Pacote verificado e reversão de código preservando atendimentos/aprendizado. [Instalação e reversão](docs/crm-implantacao-e-reversao.md).
- Busca por palavras/telefone formatado e próximo atendimento respeitando a seleção da recepção. [Busca e fila](docs/crm-busca-e-fila.md).
- Indicadores por ciclo, espera da recepção e autoria da resposta, com filtros de período e exportação CSV. [Medição e limites](docs/crm-indicadores-recepcao.md).
- Limites de atendimentos por pessoa, distribuição que respeita capacidade e expediente configurável da recepção. [Configuração e operação](docs/crm-capacidade-e-expediente.md).
- [Produção numa VPS própria, só com SMS](docs/crm-vps-producao.md): roteiro das duas VPS no `docs/vps-do-crm.md` do Clinica.
- [Plano de evolução e homologação](docs/crm-producao-plano.md): meta aberta; ainda não homologado para produção.

## Estado atual

A central usa navegação superior, menu de gestão, acesso a canais e caixa de entrada adaptada ao desktop e ao celular. [Interface, navegação e prévias](docs/crm-interface-e-navegacao.md).

O CRM funciona no navegador e continua em piloto. A leitura da agenda e do recall reais foi validada; a configuração atual de cada automação deve ser conferida em Configurações. Os envios reais estão limitados ao destinatário de teste. Confirmação, cancelamento e registro de recall passaram em PostgreSQL isolado com dados fictícios. A ativação exige modelos aprovados e remetente de produção. A avaliação de qualidade é humana, sem atribuição automática de notas por IA.

O canal de SMS está implementado e desligado até configurar o provedor. Instagram, Facebook Messenger e aplicativo desktop ainda não estão implementados. O projeto não representa paridade integral com o SplitApp.

## Executar uma demonstração

Requisito: SDK .NET 8. A demonstração usa dados fictícios e não envia mensagens.

```powershell
./tools/iniciar-crm-demo.ps1
```

Acesse http://127.0.0.1:5186.

Alternativa, definindo as variáveis de ambiente no seu sistema:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:CRM_DEMO = 'true'
$env:CRM_SEND_ENABLED = 'false'
dotnet run --project src/Clinica.Crm --no-launch-profile --urls http://127.0.0.1:5186
```

## Compilar e testar

```text
dotnet build SemDor.Crm.sln -c Debug
dotnet test SemDor.Crm.sln -c Debug
python -m unittest discover -s tests -p "test_*.py" -v
```

Os testes usam bancos isolados. Não precisam de credenciais da Meta nem do banco real da clínica.

## Organização

| Pasta | Conteúdo |
| --- | --- |
| `src/Clinica.Crm` | Aplicação web, armazenamento próprio e conectores da Meta (WhatsApp) e de SMS |
| `src/Clinica.Crm.Bridge` | Cópia histórica da ponte para regressão; publicação bloqueada |
| `src/Clinica.Domain`, `Clinica.Application`, `Clinica.Infrastructure` | Dependências históricas da ponte; nova manutenção no repositório Clinica |
| `tests` | Testes do CRM e da integração |
| `docs` | Operação, auditoria e integração |
| `deploy/crm` | Unidade de serviço, exemplo de configuração e scripts da instalação verificada |

As dependências históricas da clínica foram copiadas no commit `d026c403ab72`. A ponte canônica agora está preparada no repositório principal **Clinica**, usando suas bibliotecas atuais; a implantação ainda está pendente. Novas publicações devem partir daquele repositório. Este CRM não contém o histórico completo nem os aplicativos desktop da clínica.

## Configuração real

Veja [recall e operação](docs/crm-recall-e-operacao.md), [menu e agenda](docs/crm-agenda-e-menu.md) e [WhatsApp pela Meta](docs/crm-whatsapp-meta.md). A Infobip saiu do CRM em nov/2026 ([por quê](docs/crm-infobip-removida.md)).

Credenciais ficam em arquivos externos ao repositório. Os scripts do piloto usam a configuração local já existente e precisam ser adaptados em outro computador. Não execute os scripts de instalação diretamente em outro servidor: eles verificam um pacote e uma versão específicos da clínica. A ponte não cria nem migra o banco clínico.

O CRM local depende do computador ligado. Uso contínuo exige hospedagem e operação apropriadas. A integração da agenda escuta somente em loopback, exige chave própria e usa túnel SSH no desenvolvimento.

## Dados e segurança

Não versionar chaves, senhas, bancos, backups, anexos ou capturas que identifiquem pacientes. O `.gitignore` exclui esses artefatos comuns. Jev foi usado para revisar código-fonte; os relatórios não substituem testes nem homologação.

### Mensagens da clínica

Biblioteca com 27 respostas rápidas, 12 modelos em português e menu por botões ou lista. Administração em Configurações. [Uso e modelos preparados](docs/crm-biblioteca-mensagens.md).

### Evolução do atendimento

[Regras de acesso, conclusão, acompanhamento e validação com Jev](docs/crm-evolucao-atendimento.md). A revisão acrescenta 21 testes ao CRM (106 no total) e dois testes do envio no navegador (10 testes JavaScript no total, incluindo o seletor de modelos).

### Agenda e retornos na conversa

[Consultas, confirmações, recall de BSV/acupuntura e preparação de acompanhamento](docs/crm-contexto-integrado.md) acessíveis dentro do atendimento. O [contexto por paciente](docs/crm-contexto-por-paciente.md) separa pessoas que usam o mesmo telefone, conserva o acesso por fila e reduz os campos enviados ao navegador. Selecionar e consultar não alteram a agenda nem comprovam identidade. A validação atual de cada commit fica nas execuções do GitHub Actions; os números das entregas anteriores são evidência histórica.
