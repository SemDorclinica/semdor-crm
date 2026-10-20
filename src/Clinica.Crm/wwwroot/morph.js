// Redesenho sem piscar (out/2026). As telas da central são texto HTML montado de novo a cada
// atualização; trocar o innerHTML inteiro recria tudo — a lista "pisca", o foco e a rolagem se
// perdem e nenhuma animação consegue dizer o que é novo. morph() compara o HTML novo com o que
// está na tela e mexe só no que mudou:
//   - elementos com a mesma CHAVE (id, data-key, data-open, data-mid, data-appointment, data-notice)
//     são o mesmo elemento: ficam, só os atributos e o texto se ajustam;
//   - o que entrou ganha a classe "is-new" (motion.css anima); o que saiu é removido;
//   - campo em foco não tem o valor sobrescrito; <details> aberto continua aberto.
// Só vale para os blocos listados em MORPH (app.js): listas que se atualizam sozinhas e não
// prendem ouvintes de evento nos próprios filhos (a central usa delegação no document).
(function (root, factory) {
  const api = factory();
  if (typeof module === 'object' && module.exports) module.exports = api; else root.SemDorMorph = api;
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  const KEYS = ['id', 'data-key', 'data-open', 'data-mid', 'data-appointment', 'data-notice'];
  const keyOf = n => { if (n.nodeType !== 1) return null; for (const k of KEYS) { const v = n.getAttribute(k); if (v) return k + ':' + v; } return null; };

  function syncAttributes(from, to) {
    for (const a of [...from.attributes]) {
      if (to.hasAttribute(a.name)) continue;
      if (a.name === 'open' && from.tagName === 'DETAILS') continue; // quem abriu, abriu
      if (a.name === 'class') continue; // tratada abaixo, preservando is-new em andamento
      from.removeAttribute(a.name);
    }
    for (const a of [...to.attributes]) if (from.getAttribute(a.name) !== a.value && a.name !== 'class') from.setAttribute(a.name, a.value);
    const keep = [...from.classList].filter(c => c === 'is-new' || c === 'is-updated');
    const next = (to.getAttribute('class') || '').split(/\s+/).filter(Boolean).concat(keep);
    if ([...from.classList].join(' ') !== [...new Set(next)].join(' ')) from.setAttribute('class', [...new Set(next)].join(' '));
    if (!from.getAttribute('class')) from.removeAttribute('class');
    const doc = from.ownerDocument, focused = doc && doc.activeElement === from;
    if (!focused && ('value' in from) && from.tagName !== 'BUTTON' && from.tagName !== 'LI') {
      const v = to.tagName === 'TEXTAREA' ? to.textContent : to.getAttribute('value');
      if (v !== null && from.value !== v) from.value = v;
    }
    if ('checked' in from && !focused) from.checked = to.hasAttribute('checked');
  }

  function morphNode(from, to) {
    if (from.nodeType !== to.nodeType || from.nodeName !== to.nodeName) { from.replaceWith(to); return to; }
    if (from.nodeType === 3 || from.nodeType === 8) { if (from.nodeValue !== to.nodeValue) from.nodeValue = to.nodeValue; return from; }
    syncAttributes(from, to);
    if (from.tagName === 'TEXTAREA') return from;
    morphChildren(from, to, false);
    return from;
  }

  function morphChildren(from, to, mark) {
    const keyed = new Map();
    for (const c of from.childNodes) { const k = keyOf(c); if (k) keyed.set(k, c); }
    let cursor = from.firstChild;
    const incoming = [...to.childNodes];
    for (const next of incoming) {
      const k = keyOf(next);
      let match = null;
      if (k) match = keyed.get(k) || null;
      else if (cursor && !keyOf(cursor) && cursor.nodeName === next.nodeName) match = cursor; // sem chave: o da mesma posição
      if (match) {
        if (k) keyed.delete(k);
        if (match !== cursor) from.insertBefore(match, cursor);
        const kept = morphNode(match, next);
        cursor = kept.nextSibling;
      } else {
        from.insertBefore(next, cursor);
        if (mark && next.nodeType === 1) next.classList.add('is-new');
      }
    }
    while (cursor) { const n = cursor.nextSibling; cursor.remove(); cursor = n; }
    for (const stale of keyed.values()) if (stale.parentNode === from) stale.remove();
  }

  /** Troca o conteúdo de el pelo HTML dado, mexendo só no que mudou. Na primeira vez, nada é "novo". */
  function morph(el, markup) {
    const tpl = el.ownerDocument.createElement('template');
    tpl.innerHTML = markup;
    const first = !el.hasChildNodes();
    morphChildren(el, tpl.content, !first);
  }
  return { morph, keyOf };
});
