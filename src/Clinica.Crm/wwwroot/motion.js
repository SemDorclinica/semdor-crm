// Movimento da central (out/2026, redesenho). As telas são redesenhadas inteiras a cada
// atualização (html(...) troca o conteúdo), então uma animação presa ao CSS piscaria a lista toda a
// cada poucos segundos. Aqui se observa o que mudou e só o que é NOVO ganha uma classe:
//   - mensagem nova na conversa aberta: entra deslizando do seu lado (.is-new);
//   - tique que mudou (enviando → entregue → lida): troca com um pulo curto (.is-changed);
//   - conversa nova na lista: desce do topo (.is-new);
//   - tela que abre: sobe 6 px e aparece (.page-enter);
//   - avatar: a cor sai das iniciais, sempre a mesma para a mesma pessoa.
// Nada aqui muda dado nem regra; sem este arquivo a central funciona igual, só parada.
(function (root, factory) {
  const api = factory();
  if (typeof module === 'object' && module.exports) module.exports = api; else root.SemDorMotion = api;
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  /** A cor do avatar: 6 tons, escolhidos pelas iniciais (a mesma pessoa, a mesma cor). */
  const avatarTone = text => { let h = 0; for (const ch of String(text || '').trim()) h = (h * 31 + ch.charCodeAt(0)) >>> 0; return h % 6; };
  /** O que entrou numa lista desde a última vez: chaves novas, quando já havia uma lista antes. */
  const added = (before, now) => before ? now.filter(k => !before.has(k)) : [];

  function start(doc) {
    const reduce = () => window.matchMedia?.('(prefers-reduced-motion: reduce)').matches;
    const tone = scope => scope.querySelectorAll('.avatar').forEach(a => {
      const t = 'tone-' + avatarTone(a.textContent);
      if (!a.classList.contains(t)) { a.classList.remove(...[...a.classList].filter(c => c.startsWith('tone-'))); a.classList.add(t); }
    });

    // Conversa aberta: mensagens e tiques.
    const messages = doc.getElementById('messages');
    let shownFor = null, mids = null, ticks = new Map();
    const conversationKey = () => doc.getElementById('contactName')?.textContent + '|' + location.hash;
    if (messages) new MutationObserver(() => {
      const list = [...messages.querySelectorAll('.message[data-mid]')], key = conversationKey();
      const now = list.map(m => m.dataset.mid);
      if (key !== shownFor) {
        shownFor = key; mids = new Set(now); ticks = new Map(list.map(m => [m.dataset.mid, m.querySelector('.msg-tick')?.getAttribute('class') || '']));
        const panel = doc.getElementById('detailView'); panel?.classList.remove('is-switching'); void panel?.offsetWidth; panel?.classList.add('is-switching');
        return;
      }
      if (!reduce()) {
        const fresh = new Set(added(mids, now));
        list.forEach(m => {
          if (fresh.has(m.dataset.mid)) m.classList.add('is-new');
          const t = m.querySelector('.msg-tick'), before = ticks.get(m.dataset.mid);
          if (t && before && before !== t.getAttribute('class')) t.classList.add('is-changed');
        });
        if (fresh.size) messages.scrollTo({ top: messages.scrollHeight, behavior: 'smooth' });
      }
      mids = new Set(now); ticks = new Map(list.map(m => [m.dataset.mid, (m.querySelector('.msg-tick')?.getAttribute('class') || '').replace(' is-changed', '')]));
    }).observe(messages, { childList: true });

    // Lista de conversas: a que chegou agora desce do topo.
    const rows = doc.getElementById('rows');
    let rowIds = null;
    if (rows) new MutationObserver(() => {
      const now = [...rows.querySelectorAll('[data-open]')].map(r => r.dataset.open);
      tone(rows);
      if (!reduce()) { const fresh = new Set(added(rowIds, now)); if (fresh.size && fresh.size < now.length) rows.querySelectorAll('[data-open]').forEach(r => fresh.has(r.dataset.open) && r.classList.add('is-new')); }
      rowIds = new Set(now);
    }).observe(rows, { childList: true });

    // Avatares fora da lista (cabeçalho e ficha da conversa).
    ['contactAvatar', 'profileAvatar', 'operatorAvatar'].forEach(id => {
      const el = doc.getElementById(id); if (!el) return;
      const paint = () => tone(el.parentElement || el); paint();
      new MutationObserver(paint).observe(el, { childList: true, characterData: true, subtree: true });
    });

    // Tela que abre e, na agenda, os dias que entram em cascata na primeira leitura.
    doc.querySelectorAll('.page').forEach(page => new MutationObserver(() => {
      if (page.hidden || reduce()) return;
      // A classe fica só durante a entrada: o que for redesenhado depois não repete a cascata.
      page.classList.remove('page-enter'); void page.offsetWidth; page.classList.add('page-enter');
      clearTimeout(page._enter); page._enter = setTimeout(() => page.classList.remove('page-enter'), 700);
      if (page.id === 'page-clinic') requestAnimationFrame(() => page.querySelectorAll('.agenda-day').forEach(d => d.classList.add('is-new')));
    }).observe(page, { attributes: true, attributeFilter: ['hidden'] }));

    // Número que mudou (métricas, contadores das abas, não lidas): um pulso curto no próprio número.
    const pulse = el => { if (reduce()) return; el.classList.remove('is-updated'); void el.offsetWidth; el.classList.add('is-updated'); };
    ['metrics', 'todayMetrics', 'relMetrics', 'reportMetrics', 'qualityMetrics', 'usageMetrics', 'clinicMetrics'].forEach(id => {
      const box = doc.getElementById(id); if (!box) return;
      let before = null;
      new MutationObserver(() => {
        const now = [...box.querySelectorAll('strong')].map(s => s.textContent);
        if (before && before.length === now.length) box.querySelectorAll('strong').forEach((s, i) => { if (before[i] !== now[i]) pulse(s); });
        before = now;
      }).observe(box, { childList: true });
    });
    ['waitingCount', 'mineCount', 'unreadTotal'].forEach(id => {
      const el = doc.getElementById(id); if (!el) return; let last = el.textContent;
      new MutationObserver(() => { if (el.textContent !== last) { last = el.textContent; pulse(el); } }).observe(el, { childList: true, characterData: true, subtree: true });
    });
    doc.addEventListener('animationend', e => e.target.classList?.remove('is-updated'));
  }

  if (typeof document !== 'undefined') {
    if (document.readyState === 'loading') document.addEventListener('DOMContentLoaded', () => start(document)); else start(document);
  }
  return { avatarTone, added };
});
