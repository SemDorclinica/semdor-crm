# Correções após a revisão do Jev

Revisão concluída em 30/09/2026, sem envio real ou implantação. Não há decisão aguardando o usuário para estas correções. O relatório inicial tinha quatro critérios atendidos e três classificados como falha; encerrar a implementação sem investigar os três foi prematuro.

## Problemas reproduzidos e corrigidos

| Problema | Correção | Evidência |
| --- | --- | --- |
| Um aceite podia regredir para resultado incerto | Matriz explícita de transições; o CRM respeita o estado efetivamente devolvido pela ponte | `AcceptedCannotRegressToUncertain` falhou antes da correção e passou depois |
| Recibo antigo marcava uma consulta remarcada como avisada | O registro no contato exige a mesma revisão de origem | `LateReceiptCannotMarkARescheduledContactAsNotified` falhou antes e passou depois |
| Lembrete era liberado após chegada do paciente | A validação recusa chegada, início e atendimento já vinculados; é repetida na autorização final | `ArrivalBeforeClaimInvalidatesReminder` falhou antes e passou depois; testes adicionais cobrem alteração entre preparo e submissão |
| Havia reserva de preparação, mas não uma autorização final de uso único | Novo `/submit`, após a persistência da reserva no CRM, libera uma única chamada ao provedor. Resposta perdida gera resultado incerto sem chamada ao provedor nem tentativa automática | Testes em conexões separadas, perda de autorização e reinício |
| Uma falha posterior ao aceite deixava o contato clínico marcado como avisado | A falha desfaz apenas o marcador produzido por esse envio, na mesma revisão, preservando respostas do paciente e provas de outros envios | `FailedDeliveryClearsTheClinicalNotifiedMarker` falhou antes e passou depois; `FailedDeliveryNeverErasesAPatientsResponse` protege respostas |
| O índice de exclusividade inicialmente proposto podia barrar uma prova de entrega tardia | Exclusividade protege reservas e submissões pendentes, inclusive aceite/incerteza; comprovantes de entrega e leitura não são bloqueados pelo índice | `LateProofOfDeliveryIsRecordedEvenIfAnotherAttemptIsAlreadySending` falhou antes e passou depois |

A reserva final usa transação serializável, versão de concorrência e índice único por contato e revisão. E-mail e WhatsApp disputam a mesma proteção. A submissão exige protocolo 2; cliente antigo não obtém o conteúdo para enviar pela ponte atualizada. Uma remarcação cria outra revisão, sem reaproveitar o comprovante do horário anterior.

Não existe transação atômica entre a base clínica e o provedor externo. A validade é conferida até a autorização final. Uma alteração clínica depois dessa autorização não pode recolher uma mensagem já submetida; por isso autorização de uso único, estados explícitos, ausência de repetição automática e identificação da revisão são necessários.

## Resultado do Jev

Os relatórios anteriores foram preservados. Os sete critérios gerais foram mantidos nas comparações; os trechos de persistência e a restrição do banco foram acrescentados às evidências, pois faltavam no primeiro lote.

| Avaliação | Resultado |
| --- | --- |
| [Inicial](envios-clinico-crm-jev.json) | Quatro atendidos; validade, estados e concorrência classificados como falha |
| [Segunda](envios-clinico-crm-jev-revisao2.json) | Seis atendidos; estados ainda classificados como falha |
| [Terceira, após as correções](envios-clinico-crm-jev-revisao3.json) | Seis atendidos; o critério geral de estados permanece classificado como falha |
| [Diagnóstico específico final dos estados](envios-clinico-crm-jev-diagnostico-status-final.json) | Não identificou regressão, confusão entre aceite e entrega, criação de presença, marcador indevido após falha ou bloqueio de recibo tardio; confirmou o respeito ao estado devolvido pela ponte |

Há divergência entre o julgamento geral e as perguntas específicas. Não foi obtida aprovação integral dos sete critérios gerais. Não se deve esconder a classificação nem tratá-la como demonstração de outro defeito ainda não identificado. Os problemas concretos foram reproduzidos, corrigidos e cobertos por testes; o julgamento geral residual permanece registrado como divergência do avaliador, sem achado concreto adicional.

O Jev retorna decisões tipadas, não um parecer narrativo; a orientação oficial recomenda perguntas específicas, separadas por fator. Isso motivou o diagnóstico por hipótese, preservando a comparação geral original. [Documentação da TypeSafe](https://docs.typesafe.ai/introduction).

## Verificação e ativação

- 550 testes do CRM e 58 da ponte canônica aprovados.
- Compilação da suíte clínica sem erros; avisos preexistentes continuam presentes.
- Migração `ExclusividadeEnvioCrm` gerada, com modelo consistente. Não aplicada à base real.
- Concorrência exercitada com conexões físicas separadas em SQLite, incluindo dois consumidores, dois canais e duas solicitações de autorização. O PostgreSQL de destino e a API real ainda exigem homologação.
- Atualizar ponte e CRM juntos e aplicar a quarta migração, além das três migrações já documentadas, antes da ativação. A IA e os envios reais permanecem suspensos na demonstração.
