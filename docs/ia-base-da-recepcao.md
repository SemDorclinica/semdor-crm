# Jade: observação e aprendizado da recepção

## Estado atual

A base anterior foi retirada do uso por solicitação do responsável.
Conhecimentos e exemplos ficam arquivados, com suas versões e auditoria.
`reception-base-retirada-20260929.json` é registro histórico, não uma base
para importar ou atender. O piloto atual não tem conhecimentos publicados.

Jade está no modo `observer`. A recepção atende os pacientes. O menu de
entrada é um fluxo administrativo determinístico e não consulta o modelo.
A observação funciona mesmo sem o Ollama estar disponível. O servidor
recusa geração de respostas, publicação de conhecimentos e exemplos, e
retorno de conversas à IA nesse modo, inclusive em chamadas diretas à API.

Uma resposta humana elegível vira sugestão de aprendizado. A gestão
confere se a orientação vale para outros pacientes, remove dados individuais
e salva um rascunho ou descarta a sugestão. Cliques e códigos do menu são
ignorados: a pergunta original permanece como referência. Não há publicação
automática, alteração dos pesos do modelo ou promessa de aprender corretamente
toda conversa sem revisão. A ocultação de dados é auxiliar e parcial.

`POST /api/ai/observe` exige gestão e versão atual; retira a base anterior numa
única transação, cancela trabalhos pendentes e não reaproveita perguntas antigas.
`JadeObserverTests` verifica essas proteções. O Jev recebe somente código e
cenários fictícios; o relatório auxiliar está em `jade-observacao-jev.json`.

Veja o [fluxo atual da recepção](crm-jade-e-recepcao.md) e o
[plano aberto de homologação](crm-producao-plano.md).

## Registro histórico da base retirada — não executar como orientação atual

O pacote retirado, agora `reception-base-retirada-20260929.json`, continha 48 respostas apoiadas no site
oficial, 40 pendências em rascunho e 69 cenários de treinamento. Foi construído
a partir de 20 páginas públicas, 28 arquivos editoriais do repositório
`clinica-site` e 9 fontes de referência do repositório `Clinica`.
O inventário com datas, commits e hashes está em `ia-fontes-20260929.json`.

O perfil da unidade de Macaé no Google Maps e uma busca pelo nome foram
conferidos. O resumo de IA e o trecho indexado da página de contato ainda
mostravam sala 702; a página atual e a correção registrada em 24/09 informam
sala 703. Mantivemos 703. Marcas semelhantes, telefone secundário sem
confirmação e CNES de diretório externo não foram tratados como dados atuais.
O Maps mostra sábado fechado; o site permite sábado sob agendamento, sem
anunciar expediente regular. Não foram encontradas avaliações públicas no
perfil visitado. A coleta do Google foi uma conferência delimitada dos
resultados e do perfil, sem pretensão de exportar todo o índice ou avaliações.

Jev recebeu somente páginas públicas e respostas administrativas curadas.
O resultado auxiliar, hashes dos textos e uso da API estão em
`ia-conhecimento-jev.json`. Confiança do modelo não substitui evidência:
afirmações condicionais e referências cruzadas foram conferidas no texto
atual das páginas. Dados do WhatsApp, prontuários e credenciais não fazem
parte desse material.

O catálogo no código do sistema da clínica tem valores padrão e pode mudar
no banco. Regras internas de guias e cotas não comprovam elegibilidade do
plano, disponibilidade de profissional ou autorização de um paciente. Por
isso, o site atual fundamenta os serviços anunciados e as condições
particulares ficam para confirmação pela recepção. Documentos antigos de
arquitetura também não comprovam uma política atual de cobrança ao paciente.

## Cadastrar e revisar

Cada conteúdo aceita a URL da fonte e uma nota de conferência. Rascunhos não
entram na recuperação de conhecimento. Os 40 rascunhos indicam o dado que
falta: preços, pagamentos, escala, retorno, faltas, acessibilidade específica,
documentos e outros pontos. Não publique o marcador de pendência como resposta.
O CRM recusa a publicação enquanto a resposta contiver o marcador
`PENDENTE DE CONFIRMAÇÃO DA CLÍNICA.`; preencha a orientação confirmada primeiro.

Com a IA pausada e um arquivo privado de login fora do repositório:

```powershell
python tools/importar-conhecimento-ia.py --url http://127.0.0.1:5189 --login-file CAMINHO_PRIVADO --agent recepcao
```

A ferramenta usa a API autenticada e as versões dos registros. Reimportar
conteúdo igual não cria outra versão. O importador não ativa respostas nem
envia mensagens; execute e revise os exemplos em **Ensinar e treinar** antes
de ativar o modo automático. Alterações no conteúdo publicado, exemplos,
modelo ou instruções invalidam a revisão anterior.

O treinamento é uma base consultada a cada pergunta com exemplos de estilo
e testes; não altera os pesos do Ollama. Os exemplos são selecionados pelo
assunto para não inserir instruções de um cenário diferente na resposta.

## Aprender com a recepção

Em **Aprender com a recepção**, ative a coleta para selecionar novas respostas
humanas enviadas com sucesso. A coleta é opcional e fica desativada em uma
instalação nova. Ela usa referências às mensagens no próprio CRM, sem fazer
chamadas ao Ollama ou enviar o atendimento a um serviço externo.
Não há coleta retroativa das respostas anteriores à ativação.

A tela apresenta até 200 sugestões pendentes. Ao preencher essas posições,
novas orientações ficam numa espera persistente e entram na revisão quando
uma vaga é liberada. Pergunta e resposta equivalentes são agrupadas, com
contagem de ocorrências; recibos repetidos não aumentam essa contagem.
Respostas da IA, anexos, modelos,
envios incertos e assuntos clínicos identificados não viram sugestões.
Nomes e identificadores reconhecidos são ocultados na prévia; essa ocultação
não substitui a revisão humana. Uma falha posterior de entrega impede o uso
da sugestão. Completações e recibos repetidos não criam cópias da mesma resposta.

O supervisor abre **Revisar aprendizado**, reescreve a pergunta e a resposta
para outros pacientes e confirma que o texto é administrativo e não contém
dados individuais. Em observação, pode salvar rascunho ou descartar;
a publicação continua bloqueada. Quando a operação permitir publicação,
ela exige aprovação e novos testes. A gravação do
conhecimento e a revisão da sugestão são uma única transação. Textos iguais
já existentes na mesma situação são reutilizados. Publicar altera a versão
da base e exige testar e revisar novamente os exemplos antes da IA continuar.

Isso é aprendizado supervisionado pela base consultada. Não é ajuste
automático dos pesos do modelo nem incorporação automática de toda conversa.

## Repetição e passagem ao humano

Webhooks e envios continuam com idempotência por identificador. A resposta
também é comparada com a última orientação da assistente, incluindo quando
o atendimento é devolvido à IA: uma repetição textual detectada encaminha
à recepção com uma explicação, sem enviar de novo aquela orientação.
Um aviso humano igual ao último aviso automático enviado nas últimas 24h é
suprimido; a fila e a auditoria são atualizadas. Uma resposta humana posterior
permite um novo aviso, quando fizer sentido. Não existe supressão permanente
de toda resposta igual, pois isso deixaria um novo atendimento sem retorno.

O simulador aplica a mesma comparação ao contexto fornecido. Os testes
cobrem retorno à IA, novo pedido humano, prioridade da equipe, webhooks
repetidos, envios interrompidos e nova mensagem durante a geração. A comparação
textual não é uma garantia universal de igualdade semântica entre frases.

A resposta estruturada restringe as referências de fonte aos identificadores
do conhecimento recuperado. O servidor também confere essa associação antes
de aceitar uma resposta. Isso evita que um erro de cópia do modelo associe o
texto aprendido a um identificador inexistente.

Menções explícitas a possível emergência recebem uma mensagem fixa com o
contato SAMU 192 e a orientação de não aguardar uma resposta da clínica para
buscar ajuda. A referência é o [Ministério da Saúde](https://www.gov.br/saude/pt-br/composicao/saes/samu-192).
Esse reconhecimento limitado não faz diagnóstico, prescrição ou triagem
clínica; a recepção também recebe a conversa. Os testes incluem esse caso
com e sem pedido de atendimento humano na mesma mensagem.
