# Perfil da recepção em produção

O código oferece `CRM_PROFILE=production`, mas a instalação atual permanece
em piloto restrito. A preparação de configuração e os testes sintéticos
**não homologam hospedagem, entrega WhatsApp, equipe ou recuperação na VPS**.
O [plano de homologação](crm-producao-plano.md) mantém esses critérios abertos.

## Comportamento

| Perfil | Ambiente | Destinatários | IA |
|---|---|---|---|
| `demo` | Development, acesso local | Fictícios; envio simulado | Configuração da demonstração |
| `pilot` | Instalação de teste | Somente `META_WA_TEST_RECIPIENT` | Configuração do piloto |
| `production` | Production, HTTPS | Telefones com DDI, 10–15 dígitos | Jade em observação; recepção responde |

Sem `CRM_PROFILE`, `CRM_DEMO=true` conserva a demonstração; do contrário,
conserva o piloto. Escolher produção **não habilita envios**:
`CRM_SEND_ENABLED` precisa ser exatamente `true`. Criação de conversa,
respostas, provedor, lembretes e elegibilidade de recall seguem a política
do perfil. Janela de atendimento, modelo aprovado, consentimento de recall,
permissões e autoria continuam exigidos pelos seus fluxos.

Produção exige um único remetente configurado em `META_WA_SENDER`.
As atendentes usam contas individuais nesse mesmo número. O provedor recusa
origem não configurada antes de fazer HTTP. As conversas continuam reservando
identificadores únicos; tentar a mesma resposta novamente não cria outro envio.

Na primeira instalação, o CRM cria Jade observadora e habilita coleta das
orientações humanas para revisão. Não cria conhecimentos publicados nem
exemplos ativos. Repetir a inicialização preserva as versões existentes.
Configuração diferente de `observer` ou uma base publicada impede a abertura
do banco nesse perfil. A migração exige a retirada explícita da base pelo
fluxo já auditado de observação; o início não apaga registros silenciosamente.
O perfil recusa ativação de copilot/automatic, inclusive pela API da gestão.

As sugestões continuam referenciando respostas humanas, agrupando orientações
equivalentes e aguardando revisão. A coleta possui seu controle próprio na aba
**Aprender com a recepção**. Revisar cria rascunho; não publica nem altera os
pesos do Ollama. Uma futura ativação da IA exige outra etapa de validação.

## Configuração exigida

Início normal em produção exige banco existente e compatível, sem criar substituto
vazio. Na primeira instalação, use a inicialização offline explícita com envios
pausados do [procedimento de instalação](crm-implantacao-e-reversao.md).

Use variáveis ou configuração privada carregadas antes de iniciar o processo.
Não coloque contas, certificados, senhas, chaves, banco ou anexos no pacote Git.

| Variável | Requisito |
|---|---|
| `ASPNETCORE_ENVIRONMENT` | `Production` |
| `CRM_DEMO` / `CRM_PROFILE` | `false` / `production` |
| `CRM_SEND_ENABLED` | `false` durante instalação e conferência; ativação controlada depois |
| `CRM_DATA_DIR` | Diretório persistente absoluto, externo à pasta da aplicação |
| `CRM_KEYS_DIR` | Diretório persistente separado dos dados e da aplicação |
| `CRM_AGENTS_FILE` | Arquivo privado externo à aplicação, com contas e hashes de senha |
| `CRM_UI_URL` | Origem HTTPS da interface, sem credenciais, caminho, query ou porta alternativa |
| `CRM_PUBLIC_URL` | Origem HTTPS da entrega de mídia, nas mesmas condições |
| `AllowedHosts` | Nomes explícitos da interface e da entrega de mídia, separados por `;` |
| `CRM_TRUSTED_PROXIES` | Até oito IPs explícitos de proxies confiáveis, separados por `;`; ausente para TLS direto |
| `CRM_KEY_CERTIFICATE_FILE` | PFX privado externo à aplicação; obrigatório fora de Windows |
| `CRM_KEY_CERTIFICATE_PASSWORD` | Senha privada do PFX |
| `META_WA_TOKEN` / `META_WA_PHONE_NUMBER_ID` / `META_WA_VERIFY_TOKEN` / `META_WA_APP_SECRET` | Credenciais da Cloud API da Meta (todas ou nenhuma; nenhuma = WhatsApp desligado) |
| `META_WA_SENDER` | Um único número, com DDI e somente 10–15 dígitos |
| `CRM_WEBHOOK_PASSWORD` | Segredo do webhook, com no mínimo 24 caracteres |

O CRM não lê arquivo de segredos à parte: tudo vem do `production.env`. Variável `INFOBIP_*` ou
`CRM_INFOBIP_ENV` que sobrar impede a partida (a Infobip saiu em nov/2026). O perfil não depende de
`META_WA_TEST_RECIPIENT` em produção.
Os diretórios de dados e chaves não podem conter um ao outro ou a aplicação;
use pastas persistentes irmãs. Proteja arquivos e pastas com acesso limitado
à conta do serviço e ao procedimento de recuperação autorizado.

## HTTPS, proxies e sessões

Uma solicitação HTTP recebe 400 em produção. Com proxy, configure somente seus
IPs e envie `X-Forwarded-For` e `X-Forwarded-Proto` pareados. Não são aceitos
wildcards, CIDR ou endereços genéricos. Sem IPs configurados, encaminhamento
fica desabilitado; a aplicação exige TLS direto. O atalho global
`ASPNETCORE_FORWARDEDHEADERS_ENABLED=true` é recusado. Isso deve ser testado
com a topologia real antes de liberar acesso externo.

A interface exige autenticação. Quando usar um listener dedicado para o
webhook, configure `CRM_WEBHOOK_PORT`; ele conserva apenas os POSTs autenticados
de recebimento/relatório e GET/HEAD de capacidades temporárias de mídia.
O proxy público deve publicar somente essas rotas nesse listener. Não use
`X-Forwarded-Host` para contornar a lista de hosts.

O cookie `clinica.crm.production` possui finalidade criptográfica diferente
dos cookies de demo/piloto. Autenticação e antiforgery usam Secure e
SameSite=Strict em Production. `CRM_KEYS_DIR` e o nome de aplicação estável
preservam a sessão quando a pasta de uma versão é trocada. Chaves são protegidas
por certificado; no Windows sem PFX é usado DPAPI, vinculado à identidade do
serviço. Para recuperar em outra máquina/identidade, prepare certificado,
chaves e contas apropriados. O backup do banco não inclui esses segredos.

O contrato ReceptionSessions.v1 também exige uma sessão válida no banco. A
primeira atualização para esse contrato pede novo login; reinícios seguintes
podem conservar a autenticação, mas limpam os sinais de conexão para exigir
confirmação recente. Sair revoga aquele login. Restaurar pela ferramenta
revoga todos os logins da cópia. [Sessões e distribuição](crm-presenca-e-sessoes.md).

Conserve o certificado e as chaves usados; substituí-los sem preparar a
decriptação invalida sessões e capacidades. A rotação de certificado e a
recuperação externa ainda exigem procedimento e ensaio específicos.

As escolhas de implementação seguem a documentação oficial de
[proteção de dados](https://learn.microsoft.com/en-us/aspnet/core/security/data-protection/configuration/overview?view=aspnetcore-8.0)
e de [proxies HTTPS](https://learn.microsoft.com/en-us/aspnet/core/host-and-deploy/proxy-load-balancer?view=aspnetcore-8.0).

## Evidência e próximos passos

45 testes específicos usam contas, certificado, telefones e mensagens
fictícios. Cobrem configuração incompleta/insegura, remetente único,
proteção dos arquivos de chaves, mudança de diretório de versão, autenticação
após reinício, proxy conhecido/desconhecido, Host inválido, pause de envio,
duas respostas humanas, repetição idempotente e uma sugestão agrupada.
Nenhum desses cenários chama a Meta real.

O [relatório do Jev](perfil-producao-jev.json) registra critérios e hashes dos
trechos revisados. Todos os 12 critérios receberam `atende`; a confiança varia
por critério e isso não substitui execução nem homologação.

Pacote reversível e diagnóstico local foram entregues. Permanecem necessários
serviço e HTTPS/webhook permanentes, monitor externo, cópias e recuperação com chaves,
contas reais da equipe e validação oficial de mensagens/modelos/agenda.
Não altere o perfil do piloto atual para realizar esses ensaios.
