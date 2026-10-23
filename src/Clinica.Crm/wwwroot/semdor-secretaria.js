// O @SEMDOR DAS SECRETÁRIAS (out/2026) — a metade da tela de SemDorSecretaria.cs.
// "✨ Sugerir resposta" (campo vazio) / "✨ Melhorar texto" (campo com texto) e "Resumo".
// NUNCA envia: o texto vai para o campo e quem revisa e envia é a secretária (regra 3 do CRM).
// Desenho: docs/semdor-secretarias.md. Montado pelo app.js como os outros módulos
// (SemDorReception, SemDorRelationship): recebe as dependências, devolve render e etiqueta.
globalThis.SemDorSecretaria = { mount(ctx) {
  const { $, esc, api, toast, remember, renderDetail } = ctx;
  const sessao = () => ctx.session(), atual = () => ctx.current(), modo = () => ctx.compose();
  let pedindo = '';          // 'sugestao' | 'resumo' | '' — um pedido por vez
  let anterior = null;       // {id, texto}: o texto da secretária antes da revisão, para voltar
  let resumoDe = null;       // id da conversa cujo resumo está aberto

  const ligado = () => !!(sessao() && sessao().semdor);

  function rotulo() {
    const comTexto = $('replyText').value.trim().length > 0;
    const b = $('semdorSugerir');
    // Do tamanho do anexo e do áudio (o campo de texto é estreito com a ficha aberta): só o ✨,
    // e o nome inteiro vai na dica e para o leitor de tela.
    b.innerHTML = pedindo === 'sugestao' ? '<span class="semdor-pensando" aria-hidden="true"></span>' : '<span aria-hidden="true">✨</span>';
    const nome = pedindo === 'sugestao' ? 'O @SemDor está escrevendo…' : comTexto ? 'Melhorar o texto com o @SemDor' : 'Sugerir resposta com o @SemDor';
    b.setAttribute('aria-label', nome);
    b.title = nome + (comTexto
      ? ': corrige ortografia e tom, sem mudar o sentido. Você confere antes de enviar.'
      : ': lê a conversa e escreve uma sugestão no campo. Você revisa antes de enviar.');
  }

  // Chamado pelo renderDetail do app.js: mostra, habilita e rotula os botões.
  function render(c, pode) {
    const b = $('semdorSugerir'), r = $('semdorResumo'), d = $('semdorDesfazer');
    if (!b) return;
    const vis = ligado() && !!c;
    b.hidden = r.hidden = !vis;
    if (!vis) { $('semdorResumoPainel').hidden = true; d.hidden = true; return; }
    b.disabled = !pode || modo() !== 'reply' || !!pedindo;
    r.disabled = !!pedindo || !(c.messages && c.messages.length);
    r.innerHTML = pedindo === 'resumo' ? '<span class="semdor-pensando" aria-hidden="true"></span>Resumindo…' : '<span aria-hidden="true">✨</span> Resumo';
    d.hidden = !(anterior && anterior.id === c.id && modo() === 'reply');
    if (resumoDe !== c.id) { $('semdorResumoPainel').hidden = true; resumoDe = null; }
    rotulo();
  }

  async function sugerir() {
    const current = atual();
    if (pedindo || !current || modo() !== 'reply') return;
    const id = current.id, rascunho = $('replyText').value.trim();
    pedindo = 'sugestao'; render(current, true);
    try {
      const r = await api('conversations/' + encodeURIComponent(id) + '/semdor/sugestao', { rascunho: rascunho || null });
      if (!atual() || atual().id !== id || modo() !== 'reply') return; // trocou de conversa no meio
      if ($('replyText').value.trim() !== rascunho) { toast('Você continuou escrevendo, então a sugestão não foi colocada.'); return; }
      anterior = rascunho ? { id, texto: $('replyText').value } : null;
      $('replyText').value = r.texto;
      $('replyText').dispatchEvent(new Event('input', { bubbles: true }));
      remember();
      $('replyText').focus();
      toast(r.modo === 'revisao' ? 'Texto revisado pelo @SemDor. Confira antes de enviar.' : 'Sugestão do @SemDor no campo. Revise antes de enviar.');
    } catch (e) { if (!e.staleSession) toast(e.message || 'O @SemDor não respondeu agora.'); }
    finally { pedindo = ''; if (atual()) renderDetail(); }
  }

  function desfazer() {
    const current = atual();
    if (!anterior || !current || anterior.id !== current.id) return;
    $('replyText').value = anterior.texto; anterior = null;
    $('replyText').dispatchEvent(new Event('input', { bubbles: true }));
    remember(); renderDetail(); $('replyText').focus();
  }

  async function resumir() {
    const current = atual();
    if (pedindo || !current) return;
    const id = current.id;
    pedindo = 'resumo'; render(current, true);
    try {
      const r = await api('conversations/' + encodeURIComponent(id) + '/semdor/resumo', {});
      if (!atual() || atual().id !== id) return;
      $('semdorResumoPainel').innerHTML =
        '<header><strong><span aria-hidden="true">✨</span> Resumo do @SemDor</strong>'
        + '<button type="button" class="semdor-fechar" data-semdor-fechar aria-label="Fechar o resumo">×</button></header>'
        + '<dl><dt>O paciente quer</dt><dd>' + esc(r.quer) + '</dd>'
        + '<dt>Já foi feito</dt><dd>' + esc(r.feito) + '</dd>'
        + '<dt>Falta</dt><dd>' + esc(r.falta) + '</dd></dl>'
        + '<small>Leitura automática da conversa. Confira antes de agir.</small>';
      $('semdorResumoPainel').hidden = false; resumoDe = id;
    } catch (e) { if (!e.staleSession) toast(e.message || 'O @SemDor não conseguiu resumir agora.'); }
    finally { pedindo = ''; if (atual()) renderDetail(); }
  }

  // O aviso da gestão: a IA ligada que parou de responder diz o porquê, uma vez, no topo.
  async function conferirEstado() {
    if (!ligado() || !sessao().agentId) return;
    try {
      const e = await api('semdor/estado');
      const aviso = $('semdorAviso');
      const mostrar = e.ligada && !e.funcionando && e.ultimaFalha && e.ultimaFalha !== 'Fale com a gestão.';
      aviso.hidden = !mostrar;
      if (mostrar) aviso.querySelector('span').textContent = 'O @SemDor não está respondendo: ' + e.ultimaFalha;
    } catch { /* o aviso é ajuda, nunca derruba a tela */ }
  }

  if ($('semdorSugerir')) {
    $('semdorSugerir').addEventListener('click', sugerir);
    $('semdorResumo').addEventListener('click', resumir);
    $('semdorDesfazer').addEventListener('click', desfazer);
    $('replyText').addEventListener('input', () => { if (ligado() && !$('semdorSugerir').hidden) rotulo(); });
    $('semdorResumoPainel').addEventListener('click', e => {
      if (e.target.closest('[data-semdor-fechar]')) { $('semdorResumoPainel').hidden = true; resumoDe = null; }
    });
    $('semdorAvisoFechar').addEventListener('click', () => { $('semdorAviso').hidden = true; });
    setTimeout(conferirEstado, 4000);
    setInterval(conferirEstado, 5 * 60 * 1000);
  }

  // A etiqueta da fila, desenhada pelo conversationRow do app.js.
  function etiqueta(c) {
    if (!ligado() || !c.semdor) return '';
    const tom = c.semdor.atencao ? 'red' : 'semdor-tema';
    return '<span class="pill ' + tom + '" title="Assunto lido pelo @SemDor na última mensagem">'
      + '<span aria-hidden="true">✨</span> ' + esc(c.semdor.rotulo) + '</span>';
  }

  return { render, etiqueta };
} };
