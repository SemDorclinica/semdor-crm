// Recepção (out/2026): os avisos do dia e a ficha do paciente da conversa.
//
// Avisos: quem confirmou, quem avisou que NÃO VEM e quem não respondeu ao lembrete — a
// secretária precisa enxergar e correr atrás sem abrir o relacionamento. O sino mostra o
// número do que pede ação; o navegador avisa uma vez por novidade (se a pessoa permitiu).
//
// Ficha do paciente: o telefone não é identidade. A faixa abaixo do título da conversa diz
// qual ficha do Clinica a recepção conferiu, com a próxima consulta (dia, hora e quem atende)
// e a resposta ao lembrete; "Identificar" abre a busca pelo telefone, nome ou documento.
(function (root, factory) {
  const api = factory();
  if (typeof module === 'object' && module.exports) module.exports = api; else root.SemDorReception = api;
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  const kinds = {
    'not-coming': { label: 'Não vem', tone: 'red', verb: 'avisou que não vem' },
    'no-answer': { label: 'Sem resposta', tone: 'amber', verb: 'não respondeu ao lembrete' },
    confirmed: { label: 'Confirmou', tone: 'green', verb: 'confirmou' },
    // O @SemDor leu sintoma grave, reação ou reclamação numa mensagem ainda sem resposta.
    'semdor-atencao': { label: 'Atenção', tone: 'red', verb: 'precisa de resposta agora (lido pelo @SemDor)' }
  };
  const answerLabel = a => ({ confirmed: 'Confirmou', 'not-coming': 'Avisou que não vem' })[a] || '';
  /**
   * A resposta ao lembrete de UMA linha da agenda — a mesma palavra do balcão do Clinica
   * (regra 2 da casa): "Confirmou", "Não vem — remarcar" e "Não confirmou" (avisado, sem
   * resposta). Só fala de quem ainda vem; sem lembrete enviado não há selo, porque acusar de
   * "não confirmou" quem nunca foi avisado seria o selo mentindo.
   */
  const rowAnswer = a => {
    if (!a || a.status !== 'scheduled') return '';
    if (a.answer === 'not-coming') return 'not-coming';
    if (a.answer === 'confirmed') return 'confirmed';
    return a.confirmation === 'notified' ? 'no-answer' : '';
  };
  const rowLabel = k => ({ 'not-coming': 'Não vem — remarcar', 'no-answer': 'Não confirmou', confirmed: 'Confirmou' })[k] || '';
  /** O resumo de um dia: "1 não vem · 3 sem resposta · 2 confirmaram" (só o que existe). */
  const daySummary = list => {
    const n = k => (list || []).filter(a => rowAnswer(a) === k).length;
    return [[n('not-coming'), 'não vem', 'não vêm'], [n('no-answer'), 'sem resposta', 'sem resposta'], [n('confirmed'), 'confirmou', 'confirmaram']]
      .filter(([q]) => q).map(([q, um, varios]) => `${q} ${q === 1 ? um : varios}`).join(' · ');
  };
  const when = iso => new Date(iso).toLocaleString('pt-BR', { timeZone: 'America/Sao_Paulo', weekday: 'short', day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
  const action = n => n.kind !== 'confirmed';
  /** Quantos avisos pedem uma ação da recepção (o número do sino). */
  const pending = list => (list || []).filter(action).length;
  const firstName = n => String(n || '').trim().split(/\s+/)[0] || '';
  const dayHour = iso => {
    const d = new Date(iso), tz = { timeZone: 'America/Sao_Paulo' };
    return { day: d.toLocaleDateString('pt-BR', { ...tz, weekday: 'long', day: '2-digit', month: '2-digit' }), hour: d.toLocaleTimeString('pt-BR', { ...tz, hour: '2-digit', minute: '2-digit' }) };
  };
  /**
   * A mensagem que a recepção manda para cada aviso, já com nome, dia, hora e quem atende.
   * É RASCUNHO: entra no campo de resposta para a pessoa revisar e enviar — o CRM nunca manda
   * sozinho (regra 3 da casa). Sem acento de propósito: SMS com acento custa o triplo.
   */
  function draft(n) {
    const { day, hour } = dayHour(n.startsAt), nome = firstName(n.name), prof = n.professional ? ` com ${n.professional}` : '';
    const t = {
      'not-coming': `Ola, ${nome}! Recebemos seu aviso de que nao podera vir ${day} as ${hour}${prof}. Vamos remarcar? Responda com o melhor dia e horario para voce. Clinica SemDor`,
      'no-answer': `Ola, ${nome}! Lembrando da sua sessao ${day} as ${hour}${prof}. Voce confirma presenca? Responda SIM ou NAO. Clinica SemDor`,
      confirmed: `Ola, ${nome}! Obrigado por confirmar. Te esperamos ${day} as ${hour}. Clinica SemDor`
    }[n.kind];
    return t ? t.normalize('NFD').replace(/[̀-ͯ]/g, '') : '';
  }
  /** Avisos que ainda não foram anunciados neste navegador. */
  const fresh = (list, seen) => (list || []).filter(n => !seen.has(n.id));
  /**
   * O número do sino (out/2026, visto/lido — a regra do sino do Clinica): quantos avisos que pedem
   * ação esta atendente ainda NÃO VIU. Abrir o sino vê tudo e o número some; o que ela ainda não
   * tratou continua destacado lá dentro, porque LIDO é outra marca.
   */
  const unseen = (list, seen) => (list || []).filter(n => action(n) && !seen.has(n.id)).length;
  /** As abas do sino: o que pede ação (não vem, sem resposta) e quem confirmou. */
  const tabs = list => ({ action: (list || []).filter(action), confirmed: (list || []).filter(n => !action(n)) });

  function mount(ctx) {
    const { $, esc, api, run, toast, open, showPage } = ctx;
    let notices = [], seen = new Set(), read = new Set(), announced = new Set(), first = true, candidates = [], tab = 'action', legacy = false;

    async function conversationFor(phone, name) {
      const c = await api('conversations', { sender: 'sms', contact: phone, name: name || 'Paciente' });
      return c.id;
    }
    async function go(id, phone, name, text) {
      showPage('inbox'); await open(id || await conversationFor(phone, name));
      const box = $('replyText');
      if (text && box && !box.value.trim()) { box.value = text; box.dispatchEvent(new Event('input', { bubbles: true })); box.focus(); }
    }
    const counts = () => ({ action: pending(notices), 'not-coming': notices.filter(n => n.kind === 'not-coming').length, 'no-answer': notices.filter(n => n.kind === 'no-answer').length, confirmed: notices.filter(n => n.kind === 'confirmed').length });
    /** A lista "Quem precisa de contato" do Meu dia: os avisos que pedem ação, na ordem de ligar. */
    function renderToday() {
      const el = $('todayNotices'); if (!el) return;
      const list = notices.filter(action).slice(0, 12);
      const ini = t => String(t || '').trim().split(/\s+/).filter(Boolean).slice(0, 2).map(w => w[0]).join('').toUpperCase();
      el.innerHTML = list.map(n => `<article class="q-row notice-row" data-notice="${esc(n.id)}"><span class="avatar">${esc(ini(n.name))}</span>
        <div class="q-who"><strong>${esc(n.name)}</strong><small>${esc(kinds[n.kind].verb.charAt(0).toUpperCase() + kinds[n.kind].verb.slice(1))} · ${esc(when(n.startsAt))}${n.professional ? ' · ' + esc(n.professional) : ''}</small></div>
        <div class="q-acts"><span class="pill ${kinds[n.kind].tone}">${esc(kinds[n.kind].label)}</span><button class="small-button ${n.kind === 'not-coming' ? 'primary' : ''}" data-notice-today="${esc(n.id)}">Escrever</button></div></article>`).join('')
        || '<div class="day-empty">Ninguém desmarcou nem ficou sem responder ao lembrete.<small>Quem avisar que não vem ou não responder aparece aqui.</small></div>';
    }

    const panel = () => $('noticePanel');
    const isOpen = () => !panel().hidden;
    function item(n) {
      const k = kinds[n.kind], unread = !read.has(n.id);
      return `<button type="button" class="notice-item ${unread ? 'is-unread' : ''}" data-notice="${esc(n.id)}">
        <span class="notice-mark tone-${k.tone}" aria-hidden="true"></span>
        <span class="notice-body"><strong>${esc(n.name)}</strong><small><span class="notice-kind tone-${k.tone}">${esc(k.label)}</span> · ${esc(when(n.startsAt))}${n.professional ? ' · ' + esc(n.professional) : ''}</small></span>
        <span class="notice-go">${n.kind === 'confirmed' ? 'Abrir' : 'Escrever'}</span>${unread ? '<span class="sr-only">(não lido)</span>' : ''}</button>`;
    }
    function drawNotices() {
      const count = legacy ? pending(notices) : unseen(notices, seen), badge = $('noticeCount'), bell = $('notifications');
      badge.textContent = count > 99 ? '99+' : count; badge.hidden = !count;
      bell.title = count ? count + ' aviso(s) novo(s) da agenda' : 'Avisos da agenda';
      bell.setAttribute('aria-label', bell.title); bell.setAttribute('aria-expanded', String(isOpen()));
      const t = tabs(notices);
      $('noticeTabs').innerHTML = [['action', 'Pedem ação', t.action], ['confirmed', 'Confirmaram', t.confirmed]]
        .map(([id, label, l]) => { const u = l.filter(n => !read.has(n.id)).length; return `<button type="button" role="tab" data-notice-tab="${id}" aria-selected="${tab === id}">${label}<b class="${u ? 'has-unread' : ''}">${l.length}</b></button>`; }).join('');
      $('noticeReadAll').disabled = legacy || !notices.some(n => !read.has(n.id));
      const list = t[tab];
      $('noticeList').innerHTML = list.length ? list.map(item).join('')
        : `<div class="notice-empty"><strong>${tab === 'action' ? 'Ninguém para chamar agora' : 'Nenhuma confirmação recente'}</strong><small>${tab === 'action' ? 'Quem avisar que não vem ou não responder ao lembrete aparece aqui.' : 'Quem confirmar pelo WhatsApp ou pelo SMS aparece aqui por 48 h.'}</small></div>`;
    }
    function announce(list) {
      const novos = list.filter(n => action(n) && !seen.has(n.id) && !announced.has(n.id));
      list.forEach(n => announced.add(n.id));
      if (first) { first = false; return; } // a primeira leitura não dispara uma rajada de avisos
      if (!novos.length) return;
      const bell = $('notifications'); bell.classList.remove('is-ringing'); void bell.offsetWidth; bell.classList.add('is-ringing');
      if (isOpen()) return; // com o sino aberto ela já está vendo: nada de toast nem aviso do sistema
      const n = novos[0], text = n.name + ' ' + kinds[n.kind].verb + ' · ' + when(n.startsAt);
      toast(novos.length > 1 ? text + ` (+${novos.length - 1} aviso(s))` : text);
      if ('Notification' in window && Notification.permission === 'granted' && document.hidden)
        novos.slice(0, 3).forEach(x => new Notification('SemDor · ' + kinds[x.kind].label, { body: x.name + ' ' + kinds[x.kind].verb + ' — ' + when(x.startsAt), tag: x.id }));
    }
    async function refreshNotices() {
      try {
        try { const st = await api('notices/state'); notices = st.notices || []; seen = new Set(st.seen || []); read = new Set(st.read || []); legacy = false; }
        catch (e) { if (e?.status !== 404) throw e; notices = await api('notices'); legacy = true; } // servidor antigo: só a contagem
        announce(notices);
        if (isOpen()) markSeen(); // chegou aviso com o sino aberto: ela está vendo
        drawNotices(); if (ctx.page?.() === 'today') { renderToday(); ctx.renderToday?.(); }
      } catch { /* a central continua; o sino tenta na próxima atualização */ }
    }
    async function markSeen() {
      const ids = notices.map(n => n.id).filter(id => !seen.has(id)); if (!ids.length || legacy) return;
      ids.forEach(id => seen.add(id)); drawNotices();
      try { await api('notices/seen', { ids }); } catch { /* fica visto nesta aba; o servidor recebe na próxima abertura */ }
    }
    async function markRead(ids) {
      ids = ids.filter(id => !read.has(id)); if (!ids.length || legacy) return;
      ids.forEach(id => { read.add(id); seen.add(id); }); drawNotices();
      try { await api('notices/read', { ids }); } catch { }
    }
    function setOpen(next) {
      const p = panel(); if (p.hidden === !next) return;
      p.hidden = !next; $('notifications').setAttribute('aria-expanded', String(next));
      if (next) { markSeen(); requestAnimationFrame(() => p.querySelector('[aria-selected="true"]')?.focus({ preventScroll: true })); }
    }

    $('notifications').addEventListener('click', async e => {
      e.stopPropagation(); setOpen(panel().hidden);
      if (isOpen() && 'Notification' in window && Notification.permission === 'default') await Notification.requestPermission();
    });
    $('notifications').addEventListener('animationend', e => e.currentTarget.classList.remove('is-ringing'));
    document.addEventListener('click', e => { if (!e.target.closest('#noticePanel, #notifications')) setOpen(false); });
    document.addEventListener('keydown', e => { if (e.key === 'Escape' && isOpen()) { setOpen(false); $('notifications').focus(); } });
    $('noticeTabs').addEventListener('click', e => { const b = e.target.closest('[data-notice-tab]'); if (!b) return; tab = b.dataset.noticeTab; drawNotices(); $('noticeTabs').querySelector(`[data-notice-tab="${tab}"]`)?.focus(); });
    $('noticeReadAll').addEventListener('click', () => run(() => markRead(notices.map(n => n.id))));
    document.addEventListener('click', e => {
      const b = e.target.closest('[data-notice-today]'); if (!b) return;
      const n = notices.find(x => x.id === b.dataset.noticeToday); if (n) { markRead([n.id]); run(() => go(n.conversationId, n.phone, n.name, draft(n))); }
    });
    $('noticeList').addEventListener('click', e => {
      const b = e.target.closest('[data-notice]'); if (!b) return;
      const n = notices.find(x => x.id === b.dataset.notice); if (!n) return;
      setOpen(false); markRead([n.id]); run(() => go(n.conversationId, n.phone, n.name, draft(n)));
    });

    // ---- Ficha do paciente da conversa -------------------------------------------------
    let shown = null, cardCache = new Map();
    function visitLine(v) {
      return `${esc(when(v.startsAt))} · ${esc(v.modality)}${v.professional ? ' com ' + esc(v.professional) : ''}${answerLabel(v.answer) ? ` <span class="pill ${v.answer === 'confirmed' ? 'green' : 'red'}">${esc(answerLabel(v.answer))}</span>` : ''}`;
    }
    function strip(c, card) {
      if (!c.patientId) {
        const sugestao = card ? `Pelo telefone: <strong>${esc(card.name)}</strong>${card.upcoming[0] ? ' · próxima: ' + visitLine(card.upcoming[0]) : ''} <button type="button" class="small-button primary" data-patient-confirm="${card.id}">É este paciente</button>` : 'Paciente não identificado.';
        return `<span class="patient-strip-label">Paciente</span><span class="patient-strip-body">${sugestao}</span><button type="button" class="text-button" data-patient-search>Identificar</button>`;
      }
      const next = card?.upcoming?.[0];
      return `<span class="patient-strip-label">Paciente</span><span class="patient-strip-body"><strong>${esc(c.patientName)}</strong>${card ? (next ? ' · próxima consulta: ' + visitLine(next) : ' · sem consulta marcada') : ''}</span>${next ? '<button type="button" class="small-button primary" data-patient-agenda>Remarcar</button>' : ''}<button type="button" class="text-button" data-patient-search>Trocar</button>`;
    }
    /** O cartão da ficha (aba Paciente): quem é, se a recepção conferiu, a próxima sessão e a resposta ao lembrete. */
    const shortWhen = iso => { const d = new Date(iso), tz = { timeZone: 'America/Sao_Paulo' }; const w = d.toLocaleDateString('pt-BR', { ...tz, weekday: 'short' }).replace('.', ''); return w.charAt(0).toUpperCase() + w.slice(1) + ', ' + d.toLocaleDateString('pt-BR', { ...tz, day: '2-digit', month: '2-digit' }) + ' · ' + d.toLocaleTimeString('pt-BR', { ...tz, hour: '2-digit', minute: '2-digit' }); };
    const brDate = d => d ? new Date(d + 'T12:00:00').toLocaleDateString('pt-BR') : '';
    function sideCard(c, card) {
      if (!c.patientId && !card) return `<div class="pc-check is-missing">Paciente não identificado<button type="button" class="small-button" data-patient-search>Identificar</button></div>`;
      const next = card?.upcoming?.[0], ans = next ? rowAnswer({ status: 'scheduled', answer: next.answer, confirmation: next.answer ? 'responded' : '' }) : '';
      const check = c.patientId ? '<div class="pc-check">Ficha conferida pela recepção</div>' : `<div class="pc-check is-missing">Sugestão pelo telefone: <b>${esc(card.name)}</b><button type="button" class="small-button primary" data-patient-confirm="${card.id}">É este paciente</button></div>`;
      const nextBox = next ? `<div class="pc-next"><span class="pc-label">Próxima sessão</span><strong class="pc-when">${esc(shortWhen(next.startsAt))}</strong><span class="pc-with">${esc(next.modality || '')}${next.professional ? ' com ' + esc(next.professional) : ''}</span><div class="pc-state">${ans ? `<span class="pill ${kinds[ans].tone}">${esc(rowLabel(ans))}</span>` : '<span class="pill blue">Agendado</span>'}<button type="button" class="small-button primary" data-patient-agenda>Remarcar</button></div></div>`
        : '<div class="pc-next is-empty"><span class="pc-label">Próxima sessão</span><span class="pc-with">Sem sessão marcada</span><button type="button" class="small-button" data-open-booking>Agendar</button></div>';
      const facts = card ? [['Nascimento', brDate(card.birthDate)], ['Convênio', card.insurance], ['Última sessão', card.lastSession ? brDate(card.lastSession) + (card.lastModality ? ' · ' + card.lastModality : '') : ''], ['Documento', card.documentEnd ? 'final ' + card.documentEnd : '']].filter(([, v]) => v) : [];
      return check + nextBox + (facts.length ? `<dl class="pc-facts">${facts.map(([k, v]) => `<div><dt>${esc(k)}</dt><dd>${esc(v)}</dd></div>`).join('')}</dl>` : '') + `<button type="button" class="text-button pc-change" data-patient-search>Trocar ficha</button>`;
    }
    const paint = (c, card) => { const el = $('patientStrip'), side = $('patientCard'); if (el) el.innerHTML = strip(c, card); if (side) side.innerHTML = sideCard(c, card); };
    async function renderPatient(c) {
      const el = $('patientStrip'); if (!el) return;
      if (!c) { el.hidden = true; return; }
      el.hidden = false; shown = c.id;
      const key = c.id + ':' + (c.patientId || 0);
      paint(c, cardCache.get(key));
      if (cardCache.has(key)) return;
      try {
        const cards = await api('conversations/' + c.id + '/patients');
        const card = c.patientId ? cards.find(x => x.id === c.patientId) : (cards.filter(x => x.phoneMatch).length === 1 ? cards.find(x => x.phoneMatch) : null);
        cardCache.set(key, card || null);
        if (shown === c.id) paint(c, card);
      } catch { cardCache.set(key, null); }
    }
    function drawCandidates() {
      $('patientResults').innerHTML = candidates.map(p => `<button type="button" class="patient-card" data-patient-pick="${p.id}">
        <strong>${esc(p.name)}</strong>${p.phoneMatch ? ' <span class="pill blue">mesmo telefone</span>' : ''}
        <small>${[p.birthDate ? 'Nasc. ' + new Date(p.birthDate + 'T12:00:00').toLocaleDateString('pt-BR') : '', p.documentEnd ? 'Doc. final ' + esc(p.documentEnd) : '', esc(p.insurance || ''), p.lastSession ? 'Última sessão ' + new Date(p.lastSession + 'T12:00:00').toLocaleDateString('pt-BR') + ' (' + esc(p.lastModality) + ')' : ''].filter(Boolean).join(' · ')}</small>
        ${p.upcoming.length ? `<span class="patient-next">${p.upcoming.map(visitLine).join('<br>')}</span>` : '<span class="patient-next muted">Sem consulta marcada</span>'}
      </button>`).join('') || '<p class="muted">Nenhuma ficha encontrada. Busque pelo nome ou pelo documento.</p>';
    }
    async function search() {
      const c = ctx.current(); if (!c) return;
      $('patientResults').innerHTML = '<p class="muted">Buscando no cadastro da clínica…</p>';
      try { candidates = await api('conversations/' + c.id + '/patients?q=' + encodeURIComponent($('patientQuery').value)); drawCandidates(); }
      catch (e) { $('patientResults').innerHTML = `<p class="muted" role="alert">${esc(e.message)}</p>`; }
    }
    async function link(id) {
      const c = ctx.current(); if (!c) return;
      const p = candidates.find(x => x.id === id) || [...cardCache.values()].find(x => x?.id === id);
      await api('conversations/' + c.id + '/patient', { patientId: id, name: p?.name || '' });
      cardCache.clear(); $('patientDialog').open && $('patientDialog').close();
      toast('Paciente identificado: ' + (p?.name || '')); await ctx.reload();
    }
    let timer = null;
    document.addEventListener('click', e => {
      if (e.target.closest('[data-patient-search]')) { $('patientQuery').value = ''; candidates = []; $('patientDialog').showModal(); run(search); }
      if (e.target.closest('[data-patient-agenda]')) document.getElementById('openPatientContext')?.click();
      const confirm = e.target.closest('[data-patient-confirm]'); if (confirm) run(() => link(Number(confirm.dataset.patientConfirm)));
      const pick = e.target.closest('[data-patient-pick]'); if (pick) run(() => link(Number(pick.dataset.patientPick)));
    });
    // "Enviar mensagem" na linha da agenda: abre (ou começa) a conversa e deixa o rascunho do
    // aviso pronto para revisar — o mesmo texto do sino e do Meu dia.
    document.addEventListener('click', e => {
      const b = e.target.closest('[data-agenda-message]'); if (!b) return;
      const d = b.dataset;
      run(() => go(null, d.phone, d.name, draft({ kind: d.kind, name: d.name, startsAt: d.startsAt, professional: d.professional })));
    });
    $('patientQuery').addEventListener('input', () => { clearTimeout(timer); timer = setTimeout(() => run(search), 350); });

    /** O aviso da agenda de uma conversa (pela conversa ou pelo telefone), para o selo na lista. */
    function noticeFor(c) {
      // O aviso do @SemDor já aparece na linha como a etiqueta ✨; aqui fica o da agenda.
      const daAgenda = notices.filter(x => x.kind !== 'semdor-atencao');
      const n = daAgenda.find(x => x.conversationId === c.id) || daAgenda.find(x => x.phone && x.phone === c.contact);
      if (!n) return null;
      const d = new Date(n.startsAt), tz = { timeZone: 'America/Sao_Paulo' };
      const when = d.toLocaleDateString('pt-BR', { ...tz, weekday: 'short' }).replace('.', '') + ' ' + d.toLocaleTimeString('pt-BR', { ...tz, hour: '2-digit', minute: '2-digit' });
      return { tone: kinds[n.kind].tone, label: kinds[n.kind].label + ' · ' + when };
    }
    /**
     * O pedido da Recepção (modo Recepção, fase 2): abre — ou começa — a conversa do paciente pelo
     * WhatsApp da clínica (SMS quando o WhatsApp está desligado), liga a ficha que a recepção
     * escolheu no Clinica SE a conversa ainda não tem ficha (nunca troca a de outra pessoa do mesmo
     * telefone) e deixa o texto como rascunho. Quem envia é ela.
     */
    async function escrever(p) {
      const s = ctx.session?.(), sender = !s?.whatsappOff && s?.inboxes?.[0]?.sender || 'sms';
      showPage('inbox');
      const c = await api('conversations', { sender, contact: p.telefone, name: p.nome });
      await open(c.id);
      if (p.paciente && !c.patientId) {
        try { await api('conversations/' + c.id + '/patient', { patientId: p.paciente, name: p.nome }); cardCache.clear(); await ctx.reload(); }
        catch { toast('Conversa aberta. Confira o paciente na faixa do topo antes de enviar.'); }
      }
      const box = $('replyText');
      if (p.texto && box && !box.value.trim()) { box.value = p.texto; box.dispatchEvent(new Event('input', { bubbles: true })); box.focus(); }
    }
    return { refreshNotices, renderPatient, go, escrever, counts, renderToday, noticeFor, notices: () => notices };
  }
  return { kinds, pending, fresh, unseen, tabs, answerLabel, rowAnswer, rowLabel, daySummary, draft, mount };
});
