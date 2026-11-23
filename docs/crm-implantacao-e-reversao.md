# Instalação, atualização e reversão

`tools/crm-release.py` mantém código separado de dados, chaves, contas e
configuração privada. Usa Python 3.12+ e runtime ASP.NET Core 8. Controlador e
`crm-backup.py` ficam juntos fora das versões. O piloto atual permanece restrito.

## Preparar a distribuição

Use uma publicação nova do código confiável deste repositório. Versões anteriores
aos comandos offline desta etapa não são candidatas. O primeiro pacote inaugura
histórico; reversão exige outra versão compatível já preparada. Pacote admite
DLLs/PDBs, dependências nativas, assets públicos e JSONs conhecidos; recusa contas,
banco, env, certificados, configuração de ambiente e arquivos adicionais.
appsettings admite somente logging público/hosts padrão, sem segredos. A biblioteca
pública de respostas rápidas permanece um asset. Não há análise semântica de dados
embutidos deliberadamente em DLL, imagem ou biblioteca pública. Não empacote uma
pasta de execução. SHA-256 liga arquivos, manifesto, commit e identidade; hash
não prova autoria. Confira em canal confiável da mesma versão. Links/junctions,
travessia, dispositivos e colisões por caixa são recusados; destinos precisam ser novos.

```powershell
dotnet publish src/Clinica.Crm/Clinica.Crm.csproj -c Release -p:UseAppHost=false -p:IsTransformWebConfigDisabled=true -p:DebugType=None -p:DebugSymbols=false -o C:\CRM-build\publicacao-nova
python tools/crm-release.py pack --published C:\CRM-build\publicacao-nova --destination C:\CRM-build\pacote-novo --commit COMMIT_COMPLETO_DE_40_HEXADECIMAIS
python tools/crm-release.py verify --package C:\CRM-build\pacote-novo --manifest-sha256 HASH_INFORMADO_PELO_PACK
```

Use destino novo de publish e desative web.config: o controlador executa Kestrel
atrás de proxy, sem IIS. Assets vêm do publish, conforme a
[documentação do .NET](https://learn.microsoft.com/en-us/dotnet/core/tools/dotnet-publish).
O CI testa e disponibiliza pacote verificado do commit.
global.json seleciona SDK 8.0.4xx e seus patches para manter o formato da
publicação consistente, conforme o [contrato do SDK](https://learn.microsoft.com/en-us/dotnet/core/tools/global-json).

## Configurar e iniciar

Arquivo privado usa KEY=VALUE, sem expansão/aspas; duplicados são recusados.
Declare [perfil production](crm-perfil-producao.md) e CRM_SEND_ENABLED=false
na instalação. ASPNETCORE_URLS exige listeners http://127.0.0.1:PORTA, incluindo
webhook separado, se usado. Proxy HTTPS real deve cumprir hosts/IPs/headers do
perfil. Não exponha diretamente esses listeners. Dados/chaves/contas/configuração,
certificado e configuração privada ficam fora da instalação. Seleção é vinculada aos caminhos
persistentes de dados/chaves/contas. Configurações CRM/META_WA/ASP.NET herdadas são
limpas. Estado não guarda credenciais. Restrinja permissões à conta do serviço.
Linux exige PFX; Windows com DPAPI exige preservar identidade. FFmpeg é dependência
externa, configurada em CRM_FFMPEG, a validar no sistema de destino.

```powershell
python tools/crm-release.py stage --package C:\CRM-build\pacote-novo --installation C:\CRM\installation --manifest-sha256 HASH_CONFERIDO
python tools/crm-release.py initialize --installation C:\CRM\installation --configuration C:\CRM-private\production.env --release-id ID_DA_VERSAO
python tools/crm-release.py select --installation C:\CRM\installation --configuration C:\CRM-private\production.env --release-id ID_DA_VERSAO --backup-destination D:\CRM-backups\primeira-selecao
python tools/crm-release.py run --installation C:\CRM\installation --configuration C:\CRM-private\production.env
```

Use --dotnet CAMINHO_ABSOLUTO se necessário. Initialize é offline, exige envio
pausado/pasta vazia e recusa banco existente/arquivos adicionais. Se falhar, confira
estado parcial; não remova dados para forçar início. Início normal em produção
sempre exige banco existente, inclusive com CRM_REQUIRE_EXISTING_DATABASE=false.
Offline não cria host, inicia workers ou chama serviços; verifica esquema/colunas,
quick_check, JSON, Jade observer, zero base publicada e marcador de recuperação.
Backup também verifica anexos. Não comprova contas, entrega, chaves utilizáveis,
espaço futuro ou disponibilidade de serviços externos.

## Atualizar e reverter

Pare pelo supervisor e aguarde saída. Proxy não deve aceitar ações da equipe na
manutenção. Indisponibilidade/reentrega do webhook exige ensaio na Meta; não confirme
HTTP 200 sem persistir mensagem. Prepare novo pacote com stage e use select com
novo --release-id e novo --backup-destination. Reinicie, confira /health/ready e
percursos da recepção. Para reverter, pare novamente e execute:

```powershell
python tools/crm-release.py rollback --installation C:\CRM\installation --configuration C:\CRM-private\production.env --backup-destination D:\CRM-backups\antes-da-reversao
```

Run/stage/select reservam instalação. Seleção mantém reserva .NET/FileShare.None
no lock do banco durante backup/troca, impedindo outra instância. Dura 60 segundos;
expiração antes do commit preserva ponteiro. Backup do banco tem prazo de 30 segundos;
anexos grandes podem exceder a reserva. Valide tamanho/tempos no host real. Troca
recusa sending/processing. Após queda, reinicie versão selecionada para registrar
incertezas pelo fluxo existente e confira antes de trocar. Reinício não repete
submissão incerta. Falha de pré-validação/backup/gravação atômica conserva seleção.
Código atual danificado não impede voltar ao anterior verificado. Reversão troca
somente código, conservando banco atual, mensagens novas, aprendizado, chaves e contas.
Não restaura banco antigo. Contrato crm-v1 exige compatibilidade; alteração de
esquema/semântica requer migração/ensaio próprios. Versões/backups não são apagados
automaticamente; prepare retenção privada.

O contrato de cookies ReceptionSessions.v1 exige novo login na primeira atualização
para essa versão. Reverter para versões anteriores elimina a validação/revogação
por sessão; tal código não oferece a mesma garantia de conexão para distribuição.
Restauração pelo procedimento de backup revoga as sessões da cópia. Confira
[conexão e sessões](crm-presenca-e-sessoes.md) no ensaio de atualização/reversão.

## Supervisão e evidência

Na VPS, supervisor deve chamar python3 crm-release.py run com installation,
configuration e dotnet explícitos, usuário dedicado, parada do grupo e backoff.
Controlador encaminha SIGTERM ao filho, conservando reserva até saída. Serviço
systemd, permissões/sinais Linux, proxy/firewall, HTTPS, monitor externo e retenção
de logs ainda precisam de instalação/ensaio; esta etapa não executou essas ações.
17 testes Python cobrem pacote, integridade, reservas, falhas e reversão com registros
novos; 17 .NET cobrem host sem banco, esquema, Jade, reserva, inicialização e retomada.
Ensaio com binário real no Windows usou produção com credenciais fictícias, envio
pausado, clínica/modelo vazios: inicializou, atualizou, confirmou disponibilidade,
recusou troca ligada, detectou lock direto e reverteu mantendo registros fictícios
de entrada/aprendizado. Não comprovou TLS externo ou entrega ao telefone.
[Jev](implantacao-crm-jev.json): onze critérios atende, limites incerto, confiança
variável. Homologação permanece aberta no [plano](crm-producao-plano.md).
