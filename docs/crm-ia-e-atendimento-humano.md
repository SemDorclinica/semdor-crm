# IA, treinamento e atendimento humano

## Modos de funcionamento

O piloto atual usa **Jade · somente observar e aprender**: sem geração ou publicação, com coleta de respostas humanas para revisão em rascunho. A base anterior foi retirada do uso. Veja [Jade e aprendizado](ia-base-da-recepcao.md).

Os demais modos dependem de nova preparação e validação. A gestão escolhe **Pausada**, **Assistente da recepção** ou **Atendimento automático** em IA e treinamento.

- **Pausada:** a gestão pode testar; a IA não gera sugestões para a recepção nem inicia atendimentos automáticos.
- **Assistente:** a recepção pede uma sugestão, revisa as fontes e insere no rascunho. O envio é explícito.
- **Automático:** a assistente virtual atende novas mensagens em conversas abertas sem responsável humano. Ela mantém contexto, responde sobre informações administrativas publicadas e oferece atendimento humano. Conversas já assumidas não passam automaticamente para a IA.

O padrão continua pausado. Instalações que já tinham sugestões habilitadas permanecem no modo assistente até a gestão escolher outro modo. Em produção, a ativação exige endereço do Ollama configurado. As restrições existentes do piloto Infobip continuam valendo: envios habilitados e destinatário de teste. Esta alteração não libera disparos para outros números.

A IA não possui ferramentas, credenciais da agenda ou acesso para alterar cadastros. Agendamento, remarcação e cancelamento continuam nas funções e integrações existentes do CRM. Respostas a lembretes e recall continuam nos seus fluxos explícitos; não são executadas pelo modelo.

## Como treinar

1. **Base de conhecimento:** cadastre perguntas e orientações administrativas confirmadas pela clínica. Rascunhos e conteúdos arquivados não são usados. Publicar aprova o conteúdo como fonte factual.
2. **Ensinar e treinar:** registre perguntas fictícias, contexto anterior opcional, resposta ideal, comportamento esperado (responder ou encaminhar) e termos obrigatórios opcionais. Exemplos publicados orientam o estilo e a passagem para humano; não substituem a base factual.
3. **Execute os testes publicados:** cada exemplo é processado com a configuração e o conhecimento atuais. O sistema compara encaminhamento e presença dos termos obrigatórios. A execução é sequencial e pode ser interrompida entre testes.
4. **Revise os resultados:** as verificações automáticas não avaliam toda a qualidade nem garantem ausência de alucinações. Confira o texto e as fontes e marque Resposta adequada ou Precisa melhorar.
5. **Ative:** é necessário ter conhecimento publicado e pelo menos um exemplo publicado, com todos os exemplos testados, critérios atendidos e revisão aprovada com o treinamento atual. Em produção, resultados do simulador não contam como validação do modelo.

O treinamento usa recuperação de conhecimento e exemplos no contexto enviado ao modelo; não faz ajuste dos pesos do Ollama. Avaliar uma resposta não publica nem aprende automaticamente. Corrija a fonte ou o exemplo, publique, teste e revise novamente. Perguntas de teste podem ser transformadas em rascunhos de exemplos para revisão.

Mudanças em fontes publicadas, exemplos, modelo, comunicação, saudação, fila, mensagem de encaminhamento, limite de respostas ou assuntos de encaminhamento invalidam os testes anteriores. Para mudar a configuração de uma IA ativa, salve com a IA pausada, teste e reative. Se o treinamento mudar durante um atendimento, a IA encaminha para a recepção até que os novos testes sejam revisados.

**Simular conversa** permite perguntas sucessivas fictícias com até oito mensagens de contexto. Ao indicar encaminhamento, a simulação termina e pode ser reiniciada. A bateria de exemplos não envia WhatsApp. Em demonstração existe também um paciente fictício para testar o caminho completo de recebimento, processamento e envio simulado.

## Passagem para humano

O paciente pode escrever **HUMANO**, pedir para falar com um atendente ou selecionar **Falar com atendente**. Cada opção do menu existente também pode ser marcada como Atendimento humano. As respostas automáticas oferecem o botão quando o texto cabe no limite interativo; mensagens maiores sempre informam o comando HUMANO.

A IA encaminha quando falta conhecimento, o modelo pede apoio, o paciente sinaliza que não foi ajudado, há assunto de encaminhamento configurado, dúvida clínica reconhecida, áudio/anexo, limite de respostas atingido, falha ou resposta inválida do servidor. O reconhecimento por palavras não constitui avaliação médica completa. A equipe deve cadastrar regras e testar casos relevantes antes de usar.

A mensagem configurada em **Mensagem quando o paciente pede atendimento humano** confirma apenas um pedido explícito do paciente. Encaminhamentos iniciados pela IA usam uma mensagem própria: quando falta conhecimento publicado, ela informa que ainda não tem a informação confirmada; dúvidas clínicas e falhas do servidor também têm explicações específicas. Depois de devolver à IA, uma nova pergunta sem fonte pode gerar outro encaminhamento, mas não repete a confirmação do pedido humano anterior. A versão dessa regra faz parte da validação dos testes; ao atualizar esta política, execute e revise novamente os exemplos antes de reativar.

A conversa fica **Aguardando humano**, na fila configurada, com motivo e uma nota interna contendo as últimas mensagens do paciente. A recepção recebe o histórico original inteiro. **Assumir humano** atribui o controle à recepcionista e impede novas respostas automáticas. Outro atendente não pode tomar uma conversa atribuída; deve usar a transferência existente.

Depois de assumir, somente a ação explícita **Devolver à IA**, feita pelo responsável ou pela gestão quando não há responsável, libera a assistente. Ela inicia uma nova sessão e aguarda uma nova mensagem do paciente; não repete perguntas antigas. A janela de espera da recepção começa no encaminhamento; conversas sob controle da IA não entram no próximo atendimento humano da fila.

## Contexto, envios e recuperação

O contexto enviado ao Ollama é limitado às últimas oito mensagens externas da sessão, com até 1.500 caracteres por mensagem, mais a última pergunta e fontes selecionadas. Inclui respostas automáticas concluídas e textos que o paciente escreveu. Notas internas, telefone, nome cadastrado, arquivos, prontuário e dados da agenda não são enviados. Um paciente pode escrever informações pessoais na própria mensagem; elas fazem parte do texto enviado. Áudio não é transcrito nesta versão.

O recebimento grava o trabalho de geração na mesma transação da deduplicação. Mensagens consecutivas substituem trabalhos pendentes. Há uma pequena espera de dois segundos antes da geração e somente uma geração por instância, sem prender o recebimento de mensagens ou a agenda. Trabalhos aguardando mais de dois minutos encaminham para humano.

A geração ocorre em uma rotina separada. O envio usa a fila e o remetente Infobip existentes. Antes de reservar o envio, o CRM verifica novamente controle humano, última mensagem, sessão, configuração e revisão do conhecimento. Mensagens desatualizadas são descartadas. Um envio já submetido ao provedor não pode ser retirado; assumir exige aguardar o envio em andamento. Falhas ou resultados incertos encaminham para conferência humana, sem reenviar automaticamente.

Após reiniciar, gerações ainda sem efeito podem ser retomadas. Submissões interrompidas continuam incertas e não são reenviadas. O histórico da IA mostra resposta, fontes, decisão de encaminhamento, avaliação e situação do envio, e pode ser consultado apenas por quem tem acesso à conversa. Exemplos, configuração e base de conhecimento são restritos à gestão, com versões, auditoria e CSRF.

## Ollama em outra VPS

Configure na implantação, fora do repositório:

```text
CRM_OLLAMA_URL=https://ia.exemplo-interno/
CRM_OLLAMA_KEY=<token do proxy autenticado, se utilizado>
```

O conector utiliza `api/tags` para verificar a conexão e `api/chat` para gerar respostas estruturadas. URL e token não são configuráveis pelo navegador nem devolvidos pela API. Redirecionamentos são bloqueados, o tempo limite é 45 segundos e a resposta HTTP tem limite de 1 MB.

Use rede privada/VPN entre as VPS ou proxy HTTPS autenticado restrito à VPS do CRM. Não exponha a porta padrão do Ollama publicamente. `CRM_OLLAMA_KEY` é enviado como Bearer ao proxy; não instala autenticação no Ollama.

Instale na VPS de IA um modelo local com saída estruturada, como `qwen3:4b`, após testar desempenho e qualidade no equipamento contratado. Restrinja CPU/memória e configure `OLLAMA_NO_CLOUD=1` no serviço. O CRM não instala nem baixa modelos. Separar as VPS protege os recursos do CRM, mas não garante a correção das respostas.

A demonstração sem Ollama usa recuperação determinística da base, identificada como **Simulador · sem modelo de IA**. Ela comprova a interface e o fluxo, não a qualidade do modelo real. Nenhuma VPS foi contratada nem conectada por esta alteração.

## Verificação

Os testes usam SQLite isolado, dados fictícios e HTTP/provedor simulados. Cobrem ativação e revisão, contexto e exemplos, deduplicação, prioridade humana, novas mensagens durante geração, corrida entre assumir e reservar, alterações no treinamento, falhas de modelo e envio, áudio, limite de respostas, retorno explícito à IA, mensagens atrasadas, recuperação sem reenvio, permissões e CSRF.

Referências do protocolo: [chat do Ollama](https://docs.ollama.com/api/chat), [saída estruturada](https://docs.ollama.com/capabilities/structured-outputs) e [operação do servidor](https://docs.ollama.com/faq).
