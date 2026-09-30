# Anexos e gravação da recepção

## Comportamento

A escolha de arquivo e a gravação pertencem à conta e à conversa que
iniciaram a ação. Trocar de atendimento, sair da conta ou perder o controle
descarta a preparação. A gravação permite até dois minutos e termina com um
rascunho: a atendente confere e clica em Enviar. Áudio não aceita legenda;
o texto pode ser enviado separadamente.

O navegador escolhe entre WebM/Opus, OGG/Opus e MP4 conforme seu suporte.
O servidor converte gravações para Opus em OGG, inclusive quando a entrada
é MP4. M4A, AAC e AMR anexados são identificados como áudio. O gravador exige
`CRM_FFMPEG` apontando para um executável existente; sem conversor o botão
de gravação permanece desabilitado. Disponibilidade do caminho não substitui
a verificação de funcionamento do executável.

O CRM aceita imagens JPG/PNG de até 5 MB e outros arquivos aceitos de até
16 MB. Documentos continuam limitados a PDF e 16 MB no CRM, mesmo quando o
provedor admite outros documentos ou tamanhos maiores. Os formatos de áudio
do provedor são descritos na [documentação da Infobip](https://www.infobip.com/docs/whatsapp/message-types-and-templates/free-form-messages).

## Arquivos, sessão e controle

O conversor recebe somente os bytes enviados pela entrada padrão, sem shell
nem leitura de URLs/arquivos externos pelo demuxer, com prazo de 30 segundos.
Um resultado de gravação precisa conter cabeçalho OGG/Opus. A gravação dos
arquivos usa partes temporárias; o JSON de metadados publica o par completo
por último. Falhas e cancelamentos removem os arquivos parciais.

Uploads têm validação de sessão, CSRF, fila e responsabilidade. O limite do
multipart é definido antes de a validação CSRF ler o formulário. O servidor
confere novamente a fila e a responsabilidade após uma conversão lenta.
O cliente também recusa respostas antigas de outra sessão e reconsulta
o controle antes de anexar o resultado ao rascunho.

Mídias recebidas são baixadas apenas da origem HTTPS configurada da Infobip,
com limite de tamanho, prazo e cache por mensagem/conversa. Leitores
simultâneos compartilham a requisição; um leitor desistir não cancela os
demais. O servidor revalida a fila antes de devolver os bytes.

Os players oferecem download protegido e requisições parciais. Anexo enviado
acompanha o histórico numa transferência autorizada; rascunho não enviado
continua restrito a quem o preparou. O endereço de entrega ao provedor usa
uma capacidade com validade limitada, independente da sessão da recepção.

## Evidências e limites

`MediaStorageTests`, `MediaHttpTests`, `reception-media.test.cjs` e
`media-session.test.cjs` verificam publicação/cancelamento, download
concorrente, alteração de acesso durante espera, transferência, CSRF,
formatos, descarte e troca de sessão. O ensaio local usou FFmpeg 7.1 da roda
verificada de `imageio-ffmpeg` 0.6.0 publicada no PyPI; o binário não faz parte
do repositório. WebM, MP4 fragmentado e OGG fictícios foram convertidos pela
API real do CRM. M4A/AAC, arquivo de 2 MB, download HTTP 206 e limpeza após
entrada inválida também passaram.

No navegador, um M4A fictício ficou no rascunho, e o player/download do OGG
simulado apareceu no histórico. Nenhum microfone real foi capturado nem
mensagem externa foi enviada nesse ensaio. A Jade permaneceu observadora,
e os áudios não criaram sugestões de aprendizado. A revisão auxiliar do Jev
está em `anexos-audio-jev.json`, restrita a código e cenários fictícios.

A captura física em diferentes dispositivos e a entrega oficial no WhatsApp
ainda precisam de homologação. Identificação por assinatura não garante que
todo arquivo recebido tenha codec válido ou seja reproduzível em qualquer
navegador. O ensaio local não encerra a homologação de produção.
