# Passagem de atendimento e recuperação pela gestão

A desconexão impede novas distribuições automáticas, mas conserva os atendimentos
assumidos. Em **Operação**, a gestão consulta as conversas abertas cujo responsável
está sem sinal recente de conexão. O painel mostra até 100 conversas, ordenadas
pela espera pendente ou atualização, e informa o total quando há mais resultados.
As demais continuam na lista de atendimentos. A leitura não redistribui nada.

Ao abrir uma conversa de outra pessoa, administrador ou supervisor encontra
**Reorganizar**. O diálogo mostra paciente, fila e responsável atual. A gestão
escolhe outra pessoa habilitada ou deixa na fila e registra motivo e próximo
passo em 5 a 2.000 caracteres. A nota é interna, com autoria da gestora; o histórico
registra responsável anterior e destino reais. O comando não envia mensagens ao
paciente, não confirma consulta e não publica conteúdo no aprendizado da Jade.

Uma atribuição direta é decisão manual. A lista mostra pausa, conexão e capacidade
conhecida para a gestora conferir quem continuará. Pausa ou desconexão não proíbem
uma transferência explícita, assim como no comando já usado pela responsável.
Fila e limite de atendimentos são verificados pelo servidor antes da mudança.
Quem devolve à fila libera a vaga anterior; outra atendente precisa assumir para
responder. A antiga responsável perde a permissão de enviar novas respostas.

O servidor relê o papel da gestora, versão da conversa, destino e capacidade na
mesma transação de escrita. Um atendimento alterado por mensagem, nota, envio
ou outra transferência exige abrir novamente o diálogo com o estado atualizado.
Contexto digitado permanece em um erro; a versão não é trocada silenciosamente.
Um envio humano em andamento ou trabalho automático já em processamento impede
a mudança. Automações de recepção e IA ainda pendentes são suspensas pela tomada
humana; o comando não repete envios incertos.

Mensagens, autoria, notas anteriores, resoluções, relógios de espera e referências
de aprendizado permanecem. A devolução marca espera por humano; atribuição a outra
pessoa mantém controle humano. O contexto administrativo não vira resposta de
paciente nem cria uma sugestão de conhecimento da Jade.

A responsável continua usando **Transferir** nos próprios atendimentos. A gestão
pode reorganizar também uma conversa com responsável conectado, por exemplo numa
passagem combinada. O papel é conferido no servidor; esconder um botão não é a
fronteira de autorização. As operações HTTP exigem autenticação e antiforgery.

Conexão recente confirma um navegador comunicando-se nos últimos 120 segundos;
não prova presença física nem estabelece turnos individuais. Equipe real, entrega
oficial WhatsApp, agenda e infraestrutura continuam pendentes no
[plano de homologação](crm-producao-plano.md). A revisão do
[Jev](passagem-recepcao-jev.json) usa somente código e testes fictícios.
