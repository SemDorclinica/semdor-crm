'use strict';
// Relacionamento: as filas que a secretária confere todo dia — quem não vem há 15, 20, 30
// dias; quem é novo no BSV; quem tem consulta a renovar. As listas vêm do Clinica (ninguém
// recalcula "sumido" aqui); daqui sai a ligação, a conversa e o pedido na fila de retorno.
// As funções puras ficam exportadas para os testes em node; mount() liga a página ao app.
(function (root, factory) {
  const api = factory();
  if (typeof module === 'object' && module.exports) module.exports = api; else root.SemDorRelationship = api;
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  const tabs = { absent: 'Sem vir', 'new-bsv': 'Novo no BSV', renew: 'Consulta a renovar' };
  // As faixas que a clínica pediu (15, 20 e 30 dias). "Todos" é a lista inteira de 15+.
  const buckets = { all: 'Todos (15+ dias)', '15': '15 a 19 dias', '20': '20 a 29 dias', '30': '30 dias ou mais' };
  function bucketOf(days) { return days >= 30 ? '30' : days >= 20 ? '20' : days >= 15 ? '15' : null; }
  const plain = s => String(s ?? '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase().trim();
  function filterRows(rows, tab, bucket, query) {
    const q = plain(query), digits = q.replace(/\D/g, '');
    return (rows || []).filter(r => {
      const e = r.entry;
      if (e.list !== tab) return false;
      if (tab === 'absent' && bucket && bucket !== 'all' && bucketOf(e.days) !== bucket) return false;
      if (!q) return true;
      return plain(e.name + ' ' + e.detail + ' ' + (e.insurance || '')).includes(q) || digits.length >= 4 && e.phone.includes(digits);
    }).sort((a, b) => tab === 'renew' ? a.entry.days - b.entry.days : tab === 'absent' ? a.entry.days - b.entry.days : b.entry.days - a.entry.days);
  }
  function counts(rows) {
    const c = { absent: 0, 'new-bsv': 0, renew: 0, '15': 0, '20': 0, '30': 0, waiting: 0 };
    for (const r of rows || []) {
      c[r.entry.list] = (c[r.entry.list] || 0) + 1;
      if (r.entry.list === 'absent') { const b = bucketOf(r.entry.days); if (b) c[b]++; }
      if (!r.callbackId && !r.conversationId && !r.entry.nextAppointment) c.waiting++;
    }
    return c;
  }
  // O que a linha diz sobre o próximo passo. "Na fila" vence tudo: a ligação já tem dono.
  function status(r) {
    if (r.callbackId) return { tone: 'blue', text: 'Na fila de ligação' + (r.callbackAgent ? ' · ' + r.callbackAgent : '') + (r.callbackAttempts ? ` · ${r.callbackAttempts} tentativa(s)` : '') };
    if (r.entry.nextAppointment) return { tone: 'green', text: 'Horário marcado' };
    if (r.conversationId) return { tone: 'blue', text: 'Conversa iniciada' };
    return { tone: 'amber', text: 'Ainda sem contato' };
  }
  function daysLabel(e) {
    if (e.list === 'renew') return e.days < 0 ? `Venceu há ${-e.days} dia(s)` : e.days === 0 ? 'Vence hoje' : `Vence em ${e.days} dia(s)`;
    if (e.list === 'new-bsv') return e.days === 0 ? 'Hoje' : `Há ${e.days} dia(s)`;
    return `${e.days} dias sem vir`;
  }
  function mount(ctx) {
    const { $, esc, html, api, run, toast, date } = ctx;
    const section = $('page-relationship');
    if (!section) return { render() {} };
    let data = null, tab = 'absent', bucket = 'all', loaded = 0, loading = null, pending = null;
    const phone = p => globalThis.SemDorCallbacks?.phoneLabel ? globalThis.SemDorCallbacks.phoneLabel(p) : p;
    async function load(refresh) { data = await api('relationship' + (refresh ? '?refresh=true' : '')); loaded = Date.now(); }
    function row(r) {
      // out/2026: a direção tirou a trava de consentimento do recall e do relacionamento —
      // é a clínica falando com o próprio paciente sobre o tratamento dele. PARAR continua valendo.
      const e = r.entry, s = status(r), msgOk = true;
      const key = esc(e.list + ':' + e.patientId);
      return `<article class="callback-card" data-rel="${key}">
        <div class="callback-main"><strong>${esc(e.name)}</strong> ${e.phone ? `<a class="callback-phone" href="tel:+${esc(e.phone)}">${esc(phone(e.phone))}</a>` : ''}
          <div class="callback-tags"><span class="pill">${esc(daysLabel(e))}</span>${e.insurance ? `<span class="pill">${esc(e.insurance)}</span>` : ''}<span class="pill ${s.tone}">${esc(s.text)}</span>${e.nextAppointment ? `<span class="pill green">Na agenda: ${esc(date(e.nextAppointment))}</span>` : ''}${!msgOk ? '<span class="pill amber" title="Sem autorização de comunicação no cadastro: fale por ligação">Só ligação</span>' : ''}${e.block ? `<span class="pill red">${esc(e.block)}</span>` : ''}</div>
          <p>${esc(e.detail)}</p><small class="callback-situation">${esc(e.situation)}${e.sessions ? ' · ' + e.sessions + ' sessão(ões) na clínica' : ''}</small>
        </div>
        <div class="callback-actions">
          ${/* out/2026: a clínica não usa telefonia pelo CRM — a ação é ESCREVER ao paciente, e ela
             leva direto à conversa (abre a que existe ou começa uma por SMS). */''}
          ${e.phone && !e.block ? '<button type="button" class="primary" data-relaction="message">Enviar mensagem</button>' : ''}
        </div></article>`;
    }
    function draw() {
      const c = counts(data?.rows);
      document.querySelectorAll('[data-reltab]').forEach(b => { b.classList.toggle('selected', b.dataset.reltab === tab); b.querySelector('small').textContent = data ? String(c[b.dataset.reltab] || 0) : ''; });
      $('relBuckets').hidden = tab !== 'absent';
      document.querySelectorAll('[data-relbucket]').forEach(b => { b.classList.toggle('selected', b.dataset.relbucket === bucket); b.querySelector('small').textContent = data ? String(b.dataset.relbucket === 'all' ? c.absent : c[b.dataset.relbucket]) : ''; });
      html('relMetrics', [[c.absent, 'Sem vir há 15+ dias', 'E sem horário marcado'], [c['new-bsv'], 'Novos no BSV', 'Indicados ou começaram há até 30 dias'], [c.renew, 'Consultas a renovar', 'Vencidas ou vencendo'], [c.waiting, 'Ainda sem contato', 'Sem conversa e sem horário']]
        .map(([v, t, s]) => `<article class="metric"><div class="metric-top">${esc(t)}</div><strong>${data ? esc(v) : '—'}</strong><small>${esc(s)}</small></article>`).join(''));
      $('relSynced').textContent = data?.syncedAt ? 'Atualizado com a clínica às ' + date(data.syncedAt) : '';
      if (!data) { html('relRows', '<p class="muted">Carregando as listas da clínica…</p>'); return; }
      if (data.error) { html('relRows', `<p class="muted overdue" role="alert">${esc(data.error)}</p>`); return; }
      const list = filterRows(data.rows, tab, bucket, $('relSearch').value);
      const empty = $('relSearch').value ? 'Ninguém nesta lista com esse nome ou telefone.' : tab === 'absent' ? 'Ninguém nesta faixa sem vir e sem horário marcado.' : tab === 'new-bsv' ? 'Nenhum paciente novo no BSV para acompanhar.' : 'Nenhuma consulta a renovar.';
      html('relRows', list.map(row).join('') || `<p class="muted">${esc(empty)}</p>`);
    }
    function render() {
      draw();
      if (Date.now() - loaded > 30000 && !loading) loading = load(false).then(() => { if (ctx.page() === 'relationship') draw(); }).catch(e => ctx.error(e.message)).finally(() => { loading = null; });
    }
    const find = key => data?.rows?.find(r => r.entry.list + ':' + r.entry.patientId === key);
    section.addEventListener('click', e => {
      const t = e.target.closest('[data-reltab]'); if (t) { tab = t.dataset.reltab; draw(); return; }
      const b = e.target.closest('[data-relbucket]'); if (b) { bucket = b.dataset.relbucket; draw(); return; }
      const a = e.target.closest('[data-relaction]'); if (!a) return;
      const r = find(a.closest('[data-rel]').dataset.rel); if (!r) return;
      const kind = a.dataset.relaction;
      if (kind === 'call') {
        pending = r; $('relCallTitle').textContent = 'Pôr ' + r.entry.name + ' na fila de ligação';
        $('relCallReason').textContent = r.entry.detail; $('relCallNote').value = ''; $('relCallDialog').showModal(); return;
      }
      run(async () => {
        if (kind !== 'message') return;
        const id = r.conversationId || (await api('conversations', { sender: 'sms', contact: r.entry.phone, name: r.entry.name })).id;
        ctx.showPage('inbox'); await ctx.open(id);
      });
    });
    $('relSearch').addEventListener('input', draw);
    $('relRefresh').addEventListener('click', () => run(async () => { await load(true); draw(); toast('Listas atualizadas com a clínica.'); }));
    $('relCallForm').addEventListener('submit', e => {
      e.preventDefault(); const r = pending; if (!r) return;
      run(async () => {
        await api('relationship/call', { list: r.entry.list, patientId: r.entry.patientId, note: $('relCallNote').value });
        $('relCallDialog').close(); pending = null; toast('Na fila de ligação de Retornos e recuperação.'); await load(false); draw();
      });
    });
    return { render };
  }
  return { tabs, buckets, bucketOf, filterRows, counts, status, daysLabel, mount };
});
