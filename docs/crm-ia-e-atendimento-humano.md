# IA e atendimento humano

## O que foi implementado

Em **IA e treinamento**, supervisores e administradores cadastram perguntas e orientações administrativas. Cada conteúdo tem rascunho, publicação, arquivamento, versão e histórico de alterações. Somente conteúdos publicados participam das sugestões.

O treinamento desta primeira versão consiste em organizar e revisar a base de conhecimento. Avaliações de respostas são registradas para a equipe corrigir os conteúdos; não fazem ajuste dos pesos do modelo e não publicam nada automaticamente.

Há uma área de testes com perguntas fictícias, fontes, tempo de resposta, contagem de tokens quando informada pelo Ollama e avaliações. A configuração permite pausar sugestões, selecionar o modelo instalado, definir o estilo de comunicação, a fila de atendimento humano e a mensagem de encaminhamento. A área de testes pode ser usada pela gestão com as sugestões pausadas.

Nas conversas, a recepção pode gerar uma sugestão sobre a última mensagem de texto, conferir as fontes, aprovar e inserir no rascunho. O envio continua sendo uma ação explícita no compositor existente. Mensagens internas, anexos, telefone, nome cadastrado e prontuário não são enviados ao modelo; o texto da pergunta pode conter informações que o próprio paciente escreveu. Áudio não é transcrito nesta versão.

## Atendimento humano

- O paciente pode escrever **HUMANO**, **quero falar com um atendente** ou selecionar uma opção de menu marcada como atendimento humano.
- Na configuração do menu, cada opção tem a marcação **Atendimento humano**. O menu também informa o comando HUMANO.
- A recepção pode enviar **Oferecer atendimento humano**, uma mensagem interativa com o botão **Falar com atendente**, dentro da janela do WhatsApp. Ela usa o envio existente, com revisão de responsável, versão, destinatário de teste, idempotência e restrições do piloto.
- O recebimento registra o pedido e interrompe o menu na mesma transação que verifica mensagens duplicadas. Pedidos repetidos não criam confirmações repetidas.
- A conversa aparece como **Pediu atendimento humano**. **Assumir** ou **Assumir humano** atribui o controle à recepcionista e suspende o menu. Quem já está responsável pode assumir explicitamente o controle humano.
- Outro atendente não pode tomar uma conversa atribuída. A transferência existente continua sendo o caminho para trocar de responsável.
- Um pedido não retira o atendimento da pessoa que já está responsável. Se o controle humano já estava ativo, ele continua ativo.
- A confirmação automática do pedido humano usa a fila de envios existente. Se a equipe assumir antes de sua reserva, ela é dispensada. Um envio já em andamento precisa terminar antes de assumir; não é possível retirar uma mensagem já submetida ao provedor.

Os fluxos explícitos de confirmação/cancelamento de consulta e recall permanecem separados da IA. Nesta versão não existe resposta gerada por IA enviada automaticamente nem função do modelo para alterar a agenda ou o banco.

## Ollama em outra VPS

Na implantação do CRM, configure as variáveis externas ao repositório:

```text
CRM_OLLAMA_URL=https://ia.exemplo-interno/
CRM_OLLAMA_KEY=<token do proxy autenticado, se utilizado>
```

`CRM_OLLAMA_URL` é a URL base. O conector utiliza `api/tags` para verificar a conexão e `api/chat` para gerar sugestões. A URL e o token não são configuráveis pelo navegador nem devolvidos nas respostas da API. Redirecionamentos HTTP são bloqueados, o tempo limite é 45 segundos e há somente uma geração por vez por instância do CRM.

Use rede privada/VPN entre as VPS ou proxy HTTPS autenticado com acesso restrito à VPS do CRM. Não exponha a porta padrão do Ollama publicamente. `CRM_OLLAMA_KEY` é enviado como Bearer ao proxy; ele não habilita autenticação automaticamente no Ollama.

Na VPS de IA, instale o Ollama e um modelo que suporte resposta estruturada, por exemplo `qwen3:4b`, após avaliar seu desempenho no equipamento. Restrinja CPU e memória do serviço conforme a VPS contratada e configure `OLLAMA_NO_CLOUD=1` no serviço para manter o processamento nos modelos instalados. O CRM não instala, baixa nem treina modelos.

Verifique a conexão pela tela, selecione o nome exato do modelo instalado, publique orientações administrativas confirmadas pela clínica e teste com dados fictícios. A ativação de sugestões em produção exige um endereço configurado, mas ainda é necessário verificar a conexão e a qualidade das respostas. Nenhuma hospedagem ou contratação de VPS faz parte desta alteração.

## Falhas e revisão

Se não houver conhecimento relevante ou se a pergunta for reconhecida como pedido humano ou dúvida clínica, o sistema sugere encaminhamento à equipe. Reconhecimento por palavras não é uma avaliação médica completa. Mesmo com fontes válidas, modelos podem produzir respostas incorretas: a revisão humana é obrigatória.

Fontes inválidas, JSON inválido e indisponibilidade do servidor não habilitam envios. Alterações de configuração, de conhecimento selecionado, de fila/acesso ou da conversa durante a geração invalidam a sugestão. Aprovação de uma sugestão também exige que a conversa esteja na versão registrada e continue sob controle do responsável. A edição de rascunhos não interrompe o atendimento humano.

Em demonstração, sem servidor configurado, o teste usa recuperação de conhecimento publicada sem geração por modelo. Esse resultado é identificado como **Simulador · sem modelo de IA**. Ele não representa uma validação do Ollama real.

## Validação

Os testes usam SQLite isolado, dados fictícios e cliente HTTP simulado. Cobrem publicação e conflito de versões, pedidos humanos, duplicidade, interrupção do menu, reserva após assumir, botão interativo, seleção de fontes, falhas do provedor, geração concorrente com nova mensagem ou alteração de conhecimento, aprovação desatualizada, permissões e CSRF.

Documentação do protocolo: [chat do Ollama](https://docs.ollama.com/api/chat), [saída estruturada](https://docs.ollama.com/capabilities/structured-outputs) e [operação do servidor](https://docs.ollama.com/faq).
