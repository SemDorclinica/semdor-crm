# Sem "Encerrar" na tela e etiqueta do setor escolhido (nov/2026)

O dono pediu: *"Não precisa de encerramento, retira isso"*, *"quando buscamos um nome que está nas encerradas, não aparece
na busca"* e *"essa escolha [do menu] poderia virar uma tag na conversa"*.

## O que mudou

**Tela web**
- A aba **Encerrados** saiu.
- A aba **Todos** mostra todas as conversas, pela última mensagem, inclusive as encerradas. **Novos** e **Meus** continuam só com as abertas.
- A **busca** (nome, número, etiqueta) acha todas as conversas, em qualquer aba.
- A linha da lista e o painel da conversa não mostram mais "Concluído" nem o resultado.
- O botão Concluir já tinha saído do cabeçalho em out/2026. Não havia botão Reabrir: escrever já reabre.

**Servidor**
- O encerramento agora é **só automático**: inatividade (3 h úteis, silencioso) e fim do dia. A Auditoria continua contando os ciclos.
- `POST /api/conversations/{id}/close` e `/reopen` continuam aceitos, para os apps antigos ainda instalados, mas nenhuma tela os chama.
- Escrever numa conversa encerrada a reabre e entrega a quem escreveu (`TakeForSending`; teste `Escrever_numa_conversa_encerrada_reabre`).
- `GET /api/conversations` já entregava as encerradas, e o `desde` também (com o id em `closed`).
  - **Nada muda no contrato.** O app nativo esconde as encerradas no próprio filtro (`ConversasNaTela.cs`, Todas = `!Closed`). Esse ajuste é da tela Blazor.

**Etiqueta do setor**
- A conversa ganha a etiqueta com o nome da opção do menu (por exemplo, "SemDor Acupuntura") quando o setor é definido. Isso acontece quando o paciente:
  - toca no botão;
  - manda o número ou uma resposta curta;
  - volta ao setor de antes;
  - é mandado ao setor padrão.
- Se a etiqueta ainda não existir, ela é criada no cadastro (id `setor-<nome>`). As etiquetas de partida são gravadas junto, para não sumirem.
- Há uma etiqueta de setor por conversa: outro setor troca a etiqueta, e as manuais da equipe ficam. A equipe tira ou troca à mão.
- Nada é enviado ao paciente.
- A etiqueta vai em `Labels`, que já está no contrato.
- Quando a 1ª mensagem já é um pedido, a conversa vai à recepção **sem setor**. Nesse caso não há etiqueta, porque não houve escolha.

## UX · DX · CX
- 🧑‍💻 **UX**
  - Uma lista só, como no WhatsApp. O nome buscado sempre aparece.
  - A secretária vê de que setor é a conversa sem abri-la.
- 🛠️ **DX**
  - A etiqueta mora num arquivo (`EtiquetaDoSetor.cs`) e é chamada onde o setor é gravado.
  - O filtro da tela mudou em uma linha (`inboxSelection`).
  - Testes: `MenosMensagensAutomaticasTests` e `tests/reception-selection.test.cjs`.
- 🤝 **CX**
  - Menos passos e nada de conversa "sumida".
  - A separação dos atendimentos continua por baixo, e os relatórios não mudam.

## O que não foi feito
- **Cor fixa por etiqueta:** a etiqueta não tem campo de cor no contrato (`AppLabel`), e as telas tiram o tom do nome. Pôr cor seria uma mudança de contrato nos dois repositórios.
- **Nome curto diferente do menu** (como "Clínica da Dor"): a etiqueta usa o nome da opção do menu. Para mudar o nome, a gestão renomeia a etiqueta ou a opção.
- **Tela da Recepção nativa (Blazor):** é do Design SemDor.
