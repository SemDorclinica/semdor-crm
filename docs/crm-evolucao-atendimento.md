# Atendimento, acesso e acompanhamento

Revisão de 29/09/2026. O CRM permanece em piloto. Esta entrega melhora a operação diária e os limites de acesso; não declara paridade com o SplitApp nem homologação de produção.

## O que mudou no uso diário

- A caixa de entrada mostra atendimentos sem resposta humana e espera acima de 15 minutos. Os indicadores aplicam filtros; também é possível ordenar pela maior espera.
- Uma resposta automática não zera a espera pela equipe. Envios com falha ou resultado incerto também não contam como resposta concluída. O tempo considera minutos corridos, inclusive fora do expediente.
- Ao concluir, a atendente registra o resultado e um resumo. As opções são solicitação resolvida, agendamento realizado, orientação prestada, retorno necessário, sem retorno do paciente e contato duplicado/engano.
- O resultado “Retorno necessário” exige próximo passo, prazo futuro e responsável habilitado na fila. A tarefa e a conclusão são salvas na mesma transação: uma falha impede ambas.
- Reabrir preserva as conclusões anteriores. O histórico fica na ficha do contato. A espera de um novo ciclo considera mensagens posteriores à última conclusão.
- A transferência permite escrever contexto para a próxima atendente. Esse texto vira nota interna. A lista de responsáveis segue a fila escolhida; indisponibilidade aparece na identificação do atendente.
- Relatórios mostram resultados dos atendimentos encerrados. O filtro de período continua baseado na primeira mensagem/criação da conversa, e não na data da conclusão. Encerramentos antigos sem resultado registrado não entram nessa distribuição.
- Em telas intermediárias, a ficha fica recolhida para dar espaço à conversa. O botão da ficha abre o painel lateral, que também tem botão de fechar.
- Se o envio foi aceito e apenas a atualização do histórico falhou, a interface informa “Envio registrado”. Uma falha de rede antes da confirmação preserva o texto e a identificação da tentativa na sessão, para repetir sem criar outro envio.

O resultado é um registro administrativo feito pela atendente. Selecionar “Agendamento realizado” não cria uma consulta, comprova comparecimento nem altera o prontuário.

## Acesso

| Perfil | Conversas e anexos | Contatos e tarefas | Agenda |
| --- | --- | --- | --- |
| Administrador/supervisor | Visão de todas as filas | Visão de gestão | Visão de gestão |
| Atendente | Somente filas permitidas no perfil | Contatos ligados às filas ou à própria carteira; tarefas próprias, com conversa acessível quando vinculadas | Consultas associadas aos telefones das conversas acessíveis |

As regras são verificadas no servidor, inclusive ao acessar diretamente uma conversa ou anexo pelo endereço. A remoção de uma fila do perfil passa a valer nas próximas requisições. Os perfis existentes foram preservados; a gestão deve ajustar as filas de cada pessoa em Configurações → Equipe. Ter todas as filas atribuídas continua dando acesso a todas elas.

A atendente não pode mudar a carteira de um contato nem editar tarefas de outra pessoa. A edição das respostas rápidas é restrita à gestão. A tarefa criada na conclusão pode ser encaminhada a outro responsável elegível da mesma fila.

## Validação

- 106 testes .NET do CRM passaram, incluindo 21 novos cenários de acesso e conclusão.
- 10 testes JavaScript passaram, incluindo preservação do rascunho em falha e confirmação de envio seguida de falha de atualização.
- Verificação no navegador com dados fictícios: conclusão com retorno, tarefa criada, relatório por resultado, reabertura, transferência com contexto e painel da conversa.
- A nova tela de conclusão foi aberta no piloto e fechada sem concluir o atendimento real.
- Foi feito backup consistente do banco do piloto antes de iniciar a nova compilação. Nenhuma mensagem externa foi enviada nesta revisão.

Comandos de validação:

```text
dotnet test tests/Clinica.Crm.Tests/Clinica.Crm.Tests.csproj -c ServiceDesk
node --test tests/service-composer.test.cjs tests/template-picker.test.cjs
node --check src/Clinica.Crm/wwwroot/app.js
```

## Revisão com Jev

Foram realizadas nove chamadas ao modelo `jev-1.13.0`, com 74 avaliações de critérios. O script `tools/revisar-evolucao-jev.py` envia trechos de código e testes; não envia o banco, conversas, credenciais ou dados de pacientes. Os relatórios `crm-improvement-*-jev.json` guardam respostas e hashes dos arquivos examinados. Uma rodada não substitui testes nem garante aprovação das alterações posteriores.

As rodadas cobriram acesso, fluxo de atendimento, interface, automações e verificação dirigida. Houve pareceres divergentes, que foram confrontados com o código e os testes:

| Ponto levantado | Conferência e resultado |
| --- | --- |
| Acesso direto a conversas, anexos e ações fora da fila | O filtro de acesso cobre as rotas. Testes HTTP verificaram rejeição, inclusive com identificadores conhecidos, leitura, ações e upload. Um parecer dirigido ainda marcou falha; não foi tratado como prova contra o comportamento observado. |
| Alteração de contatos/tarefas e leitura da agenda | A revisão dirigida confirmou os limites após receber evidências adicionais; os cenários HTTP também passaram. |
| Isolamento dos envios de teste | O parecer inicial tinha contexto incompleto; a rodada dirigida incluiu o conector Infobip e reconheceu a restrição ao destinatário permitido. |
| Validação do menu | O cadastro valida quantidade, chaves e textos; a execução vincula a resposta ao menu e à conversa. Os testes cobrem resposta antiga, identificador de outra conversa e escolha de botões/lista. O construtor isolado não valida toda configuração arbitrária: a validação está no fluxo de cadastro. |
| Preservação de rascunho | Testes demonstram preservação na mesma sessão após falha de rede. Ainda não há persistência de rascunhos ao recarregar a página, sair ou expirar a sessão. |

## Limites que permanecem

O piloto local depende do computador e do túnel da integração ligados. Operação contínua ainda exige instalação e homologação de produção, monitoramento, recuperação de backup, configuração das contas da equipe e teste completo com o remetente definitivo. Os modelos preparados precisam estar aprovados no provedor para uso real. Instagram, Messenger e aplicativo desktop continuam pendentes.

Lembretes e recall devem ser ativados somente depois de validar suas configurações, destinatários, consentimento e modelos no fluxo da clínica. Esta revisão não ativou disparos nem alterou consultas reais.
