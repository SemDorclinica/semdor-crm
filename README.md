# SemDor CRM

Central de relacionamento da Clínica SemDor, com atendimento pelo WhatsApp via API oficial da Infobip e integração privada com a agenda da clínica.

## Funcionalidades

- Caixa de entrada com filas, responsáveis, transferência, histórico e notas internas.
- Recuperação pela gestão de atendimentos de quem saiu, com contexto obrigatório, destino e capacidade conferidos. [Passagem de atendimento](docs/crm-passagem-de-atendimento.md).
- Contatos, etiquetas de especialidade, funil, tarefas e respostas rápidas.
- Perfis de administrador, supervisor e atendente.
- Conexão recente da equipe para novas distribuições, pausa manual e revogação de login ao sair. [Sessões e disponibilidade](docs/crm-presenca-e-sessoes.md).
- Auditoria humana de qualidade, com critérios, evidências das conversas e histórico das avaliações.
- Menu de atendimento por opções numeradas e encaminhamento por fila, atendente e especialidade.
- Consulta da agenda, lembrete de consulta e processamento de respostas explícitas de confirmação/cancelamento.
- Anexos e modelos aprovados da Infobip; controle de duplicidade e de envios com resultado incerto.
- Recall integrado ao sistema da clínica, com prazo por modalidade, consentimento, intervalo entre contatos, limite diário, suspensão e histórico.
- Pedidos de remarcação assistida, botões de confirmação em modelos compatíveis e painel de espera/consumo.
- Acesso aos atendimentos e anexos por fila, com tarefas próprias e carteira de contatos para atendentes.
- Conclusão com resultado e resumo, histórico das conclusões e criação de tarefa para retornos pendentes.
- Transferência com contexto interno e acompanhamento do tempo sem resposta humana.
- IA e treinamento: base administrativa com publicação e versões, testes e avaliação de sugestões revisadas pela recepção, conector Ollama e escolha de atendimento humano por texto/menu/botão. [Operação e implantação](docs/crm-ia-e-atendimento-humano.md).
- Jade em observação: respostas humanas para revisão em rascunho; geração e publicação bloqueadas. A base anterior saiu de uso. [Aprendizado da recepção](docs/ia-base-da-recepcao.md).
- Um WhatsApp com várias atendentes, menu por clínica e especialidade, filtros e processamento separado da agenda. [Fluxo e validação](docs/crm-jade-e-recepcao.md).
- Envios independentes entre conversas, limite de concorrência e prazo com resultado incerto sem repetição automática. [Operação de envio](docs/crm-recepcao-envios.md).
- Backup online do banco/anexos, verificação de integridade e restauração isolada que suspende ações antigas. [Recuperação e ensaio](docs/crm-backup-e-recuperacao.md).
- Áudio com formatos do navegador, conversão para Opus/OGG, proteção de sessão e download com acesso por fila. [Anexos e gravação](docs/crm-anexos-e-audio.md).
- Perfil explícito de produção para um remetente, Jade observadora, HTTPS e chaves de sessão persistentes. [Configuração e limites](docs/crm-perfil-producao.md).
- Saúde da operação, disponibilidade do banco/rotina de recepção, alertas e códigos seguros de diagnóstico. [Operação e limites](docs/crm-diagnostico-operacional.md).
- Tempos corrido e em expediente, com calendário prospectivo e amostra explícita. [Medição da recepção](docs/crm-tempos-em-expediente.md).
- Pacote verificado e reversão de código preservando atendimentos/aprendizado. [Instalação e reversão](docs/crm-implantacao-e-reversao.md).
- Busca por palavras/telefone formatado e próximo atendimento respeitando a seleção da recepção. [Busca e fila](docs/crm-busca-e-fila.md).
- Indicadores por ciclo, espera da recepção e autoria da resposta, com filtros de período e exportação CSV. [Medição e limites](docs/crm-indicadores-recepcao.md).
- Limites de atendimentos por pessoa, distribuição que respeita capacidade e expediente configurável da recepção. [Configuração e operação](docs/crm-capacidade-e-expediente.md).
- [Plano de evolução e homologação](docs/crm-producao-plano.md): meta aberta; ainda não homologado para produção.

## Estado atual

O CRM funciona no navegador e continua em piloto. A leitura da agenda e do recall reais foi validada; a configuração atual de cada automação deve ser conferida em Configurações. Os envios reais estão limitados ao destinatário de teste. Confirmação, cancelamento e registro de recall passaram em PostgreSQL isolado com dados fictícios. A ativação exige modelos aprovados e remetente de produção. A avaliação de qualidade é humana, sem atribuição automática de notas por IA.

Instagram, Facebook Messenger e aplicativo desktop ainda não estão implementados. O projeto não representa paridade integral com o SplitApp.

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

Os testes usam bancos isolados. Não precisam de credenciais da Infobip nem do banco real da clínica.

## Organização

| Pasta | Conteúdo |
| --- | --- |
| `src/Clinica.Crm` | Aplicação web, armazenamento próprio e conector Infobip |
| `src/Clinica.Crm.Bridge` | Serviço privado de integração com a agenda |
| `src/Clinica.Domain`, `Clinica.Application`, `Clinica.Infrastructure` | Dependências da clínica usadas pela ponte |
| `tests` | Testes do CRM e da integração |
| `docs` | Operação, auditoria e integração |
| `deploy/crm` | Unidade de serviço, exemplo de configuração e scripts da instalação verificada |

As dependências da clínica foram copiadas do projeto original no commit `d026c403ab72`. Alterações futuras nesses modelos devem ser conciliadas com o sistema da clínica. Este repositório não contém o histórico completo nem os aplicativos desktop da clínica.

## Configuração real

Veja [recall e operação](docs/crm-recall-e-operacao.md), [menu e agenda](docs/crm-agenda-e-menu.md) e [evolução do piloto Infobip](docs/crm-infobip.md).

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
