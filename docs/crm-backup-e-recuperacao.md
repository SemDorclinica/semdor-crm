# Backup e recuperação isolada

`tools/crm-backup.py` usa Python 3.12 ou posterior, sem bibliotecas externas,
credenciais ou chamadas de rede. A cópia usa a API de backup do SQLite,
incluindo transações confirmadas no WAL, e verifica integridade e esquema.
Pode ser executada com o CRM ligado. A publicação só acontece depois de
verificar banco, anexos e manifesto. O destino precisa ser novo e separado
da origem; nenhum banco em uso é substituído.

O banco preserva conversas, identificadores de entrada/saída, equipe, tarefas,
base, sugestões da Jade, marcadores de captura e avaliações de qualidade.
Os anexos incluem pares completos `.json`/`.bin` de conversas presentes no
snapshot e caches de mensagens desse snapshot. Anexos referenciados pelo banco
precisam existir e corresponder à conversa e ao tamanho informado.
Conversões temporárias e arquivos incompletos não entram na cópia.
Ao restaurar pela ferramenta, sessões de login da cópia são revogadas e exigem
nova entrada. Isso impede reativar um cookie anterior ao logout; aprendizados,
marcadores de captura e perfis da equipe continuam preservados.
Mídia recebida ainda não baixada no CRM continua dependente da Infobip; o
backup não consulta o provedor para recuperar arquivos remotos.

## Criar e conferir

Crie primeiro uma pasta privada de backups. Substitua os caminhos fictícios:

```powershell
python tools/crm-backup.py create --data-dir 'C:\CRM\dados' --destination 'D:\BackupsPrivados\crm-20260930'
python tools/crm-backup.py verify --backup 'D:\BackupsPrivados\crm-20260930'
```

O resultado mostra apenas contagens e integridade. O manifesto registra
formato, data, tamanhos e SHA-256. A verificação recusa arquivos alterados,
ausentes ou adicionais, caminhos fora do padrão e links/junctions. Os hashes
detectam alteração; não comprovam autoria de uma cópia recebida de terceiros.

Backups contêm dados privados do CRM e não são criptografados pela ferramenta.
Use armazenamento privado com controle de acesso e criptografia do volume.
Arquivos de credenciais, contas de login, chaves da proteção de dados e logs
ficam fora da cópia. Sua recuperação exige a configuração privada apropriada;
sessões e links temporários de arquivos podem precisar ser recriados.

## Restaurar para conferência

```powershell
python tools/crm-backup.py restore --backup 'D:\BackupsPrivados\crm-20260930' --destination 'C:\CRM\restauracao-isolada'
```

A restauração verifica os arquivos copiados novamente antes da publicação.
Ela não aponta o aplicativo para a cópia nem inicia serviços. O banco
restaurado mantém histórico e aprendizado, mas faz estas mudanças auditadas:

- Mensagens em `sending` passam a `uncertain`.
- Trabalhos `flowjob` pendentes ficam bloqueados; os que estavam processando
  ficam incertos, inclusive ações da agenda que exigem conciliação.
- Trabalhos de geração de IA são suspensos. Jade fica em observação, desabilitada.
- Menu, lembretes e recall ficam desabilitados; menus em conversas são removidos.
- A cópia ganha `recovery-required.json` com o hash do manifesto original.

Uma cópia antiga não sabe o que foi enviado ou alterado depois de sua criação.
Antes de qualquer retomada, concilie identificadores e recibos com a Infobip,
mudanças com a agenda e atendimentos mais recentes com o histórico disponível.
Não basta tornar `queued` novamente os trabalhos bloqueados.

Enquanto o marcador existir, o CRM recusa iniciar em modo real. A conferência
pode usar uma instância de demonstração local, em outra porta, com conexões
da clínica e do Ollama vazias:

```powershell
$env:ASPNETCORE_ENVIRONMENT = 'Development'
$env:CRM_DEMO = 'true'
$env:CRM_SEND_ENABLED = 'false'
$env:CRM_DATA_DIR = 'C:\CRM\restauracao-isolada'
$env:CRM_CLINIC_URL = ''
$env:CRM_CLINIC_KEY = ''
$env:CRM_OLLAMA_URL = ''
$env:CRM_OLLAMA_KEY = ''
$env:CRM_WEBHOOK_PORT = ''
dotnet run --project src/Clinica.Crm --no-launch-profile --urls http://127.0.0.1:5191
```

A equipe configurada na demonstração precisa corresponder às contas do banco
para validar seus acessos; não use a demonstração para substituir permissões.
Depois da conciliação operacional, pare a instância isolada, preserve o
marcador como registro com outro nome e prepare a configuração real externa.
Liberar o marcador não reativa automações nem desbloqueia trabalhos antigos.
Retomada em produção exige procedimento de implantação e conferência da equipe.

## Evidência em 30/09/2026

- 18 testes Python passaram; um ensaio de symlink foi ignorado porque o usuário
  local não tem permissão para criá-lo. O ensaio real de junction no Windows
  passou, incluindo origem e diretório de mídia.
- Seis testes .NET confirmaram o bloqueio de início real e de conexões da
  clínica/modelo na demonstração restaurada. A suíte .NET completa passou:
  234 testes do CRM e 14 da ponte.
- Os testes cobriram WAL confirmado/não confirmado, escrita online, arquivos
  corrompidos/ausentes, caminhos inválidos, destino existente, mudança durante
  cópia, captura de aprendizado, identificadores e avaliações de qualidade.
- Demo e piloto local tiveram backup completo verificado, sem upload. Uma
  cópia da demo iniciou em porta separada, sem modelo ou agenda conectados;
  a API mostrou as mesmas sugestões e serviu o documento fictício com hash igual.
- Jev revisou código e cenários fictícios: [relatório](recuperacao-crm-jev.json).

O ensaio operacional foi feito no Windows local. Frequência, retenção,
armazenamento externo privado, restauração na VPS e retomada com a equipe
real continuam pendentes. Esta etapa não homologa o CRM para produção.
