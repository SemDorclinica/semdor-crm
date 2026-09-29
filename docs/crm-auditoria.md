# Auditoria de qualidade — Clínica SemDor

Disponível na aba **Auditoria**, em http://127.0.0.1:5187/#quality.

## Como começar hoje

1. Entre com uma conta de **administrador ou supervisor**. No piloto, Recepção é a administradora existente; Agendamento é atendente e não acessa avaliações.
2. Abra Auditoria, escolha período e atendente participante. Comece por conversas com alerta e depois revise uma amostra das demais: ausência de alerta não comprova qualidade.
3. Clique em Revisar conversa. O histórico mostra quem escreveu cada mensagem. Em transferências, escolha a pessoa a avaliar e considere as mensagens das demais apenas como contexto.
4. Avalie cordialidade, entendimento da necessidade, clareza, encaminhamento/resolução e confirmação/continuidade. Selecione mensagens como evidência e escreva a justificativa.
5. Registre se a necessidade foi resolvida, exige retorno ou permanece inconclusiva. Para retorno, informe plano de ação e prazo.
6. Salve um rascunho ou conclua. A avaliação anterior continua acessível em Histórico de avaliações. Devolutivas e planos ficam restritos à gestão; não são enviados automaticamente.

## Critérios e nota

Cada critério recebe 0 (não atende), 1 (atende parcialmente), 2 (atende) ou Não avaliável. A nota é a média dos critérios avaliáveis, convertida em percentual. Não avaliável não vira zero. Rascunhos e avaliações sem critérios avaliáveis não têm nota.

A conclusão exige os cinco critérios preenchidos, justificativa de ao menos dez caracteres por critério e evidência para cada item com nota. Cordialidade e clareza exigem uma resposta confirmada da própria atendente avaliada. Sem resposta confirmada dessa pessoa, use Não avaliável nesses critérios.

Acompanhe também as médias por critério e o tamanho da amostra. Uma avaliação com poucos critérios avaliáveis não comprova qualidade geral. A média corresponde apenas à seleção revisada, não a toda a atuação da funcionária. Autoavaliações são identificadas. A ferramenta não toma decisões trabalhistas nem avalia condutas médicas.

## O que é automático

A triagem local destaca mensagens sem resposta posterior, encerramento com pendência, expressões específicas de pedido de esclarecimento/reclamação, arquivos que precisam de revisão e envios com falha ou sem confirmação. O alerta de espera fica em atenção a partir de 15 minutos corridos, incluindo fora de expediente; não é um SLA de desempenho. Expressões encontradas não provam que uma reclamação continua sem solução.

Os alertas não classificam emoções ou intenções, não dão nota automática de cordialidade e não inferem satisfação apenas porque o atendimento foi encerrado. Áudios, documentos, imagens e vídeos precisam ser abertos e conferidos pela gestora. Não há transcrição nesta versão.

## Histórico e acesso

As avaliações são armazenadas separadamente das conversas e não aparecem nos dados compartilhados dos atendentes. Listar, ler e salvar exigem perfil de gestão no servidor. A identidade da revisora, data, nota calculada e cópia das mensagens são definidas pelo servidor.

Cada salvamento acrescenta uma versão ao banco SQLite. Alterações concorrentes de revisão ou de conversa são recusadas. Novas mensagens ou alterações relevantes sinalizam revisões antigas como desatualizadas e as excluem das médias atuais. Confirmações de entrega/leitura não invalidam a revisão. O histórico é preservado pela aplicação; não é um registro externo inviolável contra edição direta do banco.

Os filtros consideram a data da primeira mensagem/criação e as participantes registradas. Exportar seleção gera CSV para a gestão, com notas, conclusões, plano de ação e alertas. O arquivo exportado deve ser guardado como informação interna.

## Jev e verificação

O Jev 1.13.0 foi utilizado para revisar nove garantias da implementação: acesso, evidências, autoria, revisão humana, histórico, concorrência, itens não avaliáveis, ausência de envio externo e plano de retorno. Recebeu somente código-fonte, sem conversas reais, dados de pacientes ou credenciais da Infobip. Relatório: `crm-audit-jev.json`. Esta é uma revisão auxiliar, não substitui testes nem a análise da gestora.

40 testes executáveis passaram, incluindo sete testes novos da auditoria. Também foram verificados por HTTP os bloqueios de listagem, consulta e salvamento para atendente, e no navegador o rascunho, seleção de evidência, conclusão e preservação da avaliação anterior. Todos os testes de avaliação utilizaram dados fictícios; nenhuma nota foi registrada em conversas reais.

Para compilar o servidor desta entrega: `dotnet build src/Clinica.Crm/Clinica.Crm.csproj -c AuditFinal`. O iniciador do piloto foi atualizado. O banco anterior foi copiado com a API de backup SQLite antes da troca.
