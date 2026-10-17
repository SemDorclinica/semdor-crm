'use strict';
// Retornos e recuperação: pedidos de ligação (WhatsApp, SMS, site, telefone, campanha) e as
// ações de canal na conversa (continuar por SMS ou WhatsApp, pedir retorno). As funções
// puras ficam exportadas para os testes em node; mount() liga a página ao app.
(function (root, factory) {
  const api = factory();
  if (typeof module === 'object' && module.exports) module.exports = api; else root.SemDorCallbacks = api;
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  const GSM = '@£$¥\n\r !"#%&\'()*+,-./0123456789:;<=>?ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz';
  // Mesma regra do servidor (SmsChannel.ToGsm): o que sai é sem acento, e um acento custaria o triplo.
  function toGsm(text) {
    return String(text ?? '').replace(/[“”]/g, '"').replace(/[‘’]/g, "'").replace(/[—–]/g, '-').replace(/…/g, '.').replace(/·/g, '-')
      .replace(/º/g, 'o').replace(/ª/g, 'a').normalize('NFD').replace(/[̀-ͯ]/g, '')
      .split('').map(c => GSM.includes(c) ? c : ' ').join('');
  }
  function smsCount(text) {
    const t = toGsm(text).trim();
    return { chars: t.length, parts: t.length === 0 ? 0 : t.length <= 160 ? 1 : Math.ceil(t.length / 153), text: t };
  }
  function mobile(phone) {
    const p = String(phone ?? '');
    if (!/^\d+$/.test(p)) return false;
    return p.startsWith('55') ? p.length === 13 && p[4] === '9' && p[2] !== '0' : p.length >= 10 && p.length <= 15;
  }
  const origins = { confirmacao: 'Sem resposta à confirmação', whatsapp: 'WhatsApp', sms: 'SMS', site: 'Site / formulário', telefone: 'Telefone', campanha: 'Campanha', recall: 'Recall', indicacao: 'Indicação', relacionamento: 'Relacionamento', manual: 'Cadastro manual', total: 'Total' };
  const results = { answered: 'Atendeu', 'no-answer': 'Não atendeu', voicemail: 'Caixa postal', busy: 'Ocupado', 'wrong-number': 'Número errado' };
  const outcomes = { scheduled: 'Agendou', resolved: 'Resolvido sem agendar', 'no-interest': 'Sem interesse', unreachable: 'Sem contato', 'wrong-number': 'Número errado', duplicate: 'Duplicado' };
  const preferred = { any: 'Qualquer horário', morning: 'Manhã', afternoon: 'Tarde' };
  // "Atrasados" é o que mais importa: quem pediu e ainda não foi chamado no prazo.
  function filterCallbacks(views, mode, actor, query, now = Date.now()) {
    const q = String(query ?? '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase().trim();
    const digits = q.replace(/\D/g, '');
    return views.filter(v => {
      const c = v.item;
      if (mode === 'done' ? c.state !== 'done' : c.state !== 'open') return false;
      if (mode === 'late' && !(Date.parse(c.dueAt) < now)) return false;
      if (mode === 'mine' && c.agentId !== actor) return false;
      if (!q) return true;
      const text = (c.name + ' ' + c.reason + ' ' + c.campaign).normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase();
      return text.includes(q) || digits.length >= 4 && c.phone.includes(digits);
    }).sort((a, b) => mode === 'done' ? Date.parse(b.item.closedAt) - Date.parse(a.item.closedAt) : Date.parse(a.item.dueAt) - Date.parse(b.item.dueAt));
  }
  function phoneLabel(p) {
    const s = String(p ?? '');
    return s.startsWith('55') && s.length >= 12 ? `(${s.slice(2, 4)}) ${s.slice(4, s.length - 4)}-${s.slice(-4)}` : '+' + s;
  }
  function smsCard(session, conversations, esc) {
    const sms = session.sms || {};
    const count = (conversations || []).filter(c => c.channel === 'sms').length;
    return `<article class="connection-card"><span class="channel-badge sms-badge">SMS</span><h2>SMS</h2><p>${sms.enabled
      ? 'Responder, convidar de volta e retornar pedidos por mensagem de texto. Sem janela de 24 horas, somente texto, para celulares.'
      : 'Configure o provedor (Zenvia, Twilio ou API própria — o mesmo do lembrete do Clinica) para responder e convidar pacientes por SMS.'}</p><span class="pill ${sms.enabled ? 'green' : 'amber'}">${sms.enabled ? esc('Configurado · ' + sms.provider) : 'Não configurado'}</span><div class="number-item">Conversas por SMS<small>${count ? count + ' atendimento(s)' : 'Aguardando a primeira mensagem'}</small></div></article>`;
  }
  function mount(ctx) {
    const { $, esc, html, api, run, toast, agent, date } = ctx;
    let views = [], summary = null, mode = 'open', loaded = 0, action = null;
    const section = $('page-callbacks');
    if (!section) return { render() {}, renderContact() {} };
    const manager = () => typeof ctx.canManage === 'function' && ctx.canManage();
    async function load() {
      views = await api('callbacks?state=all'); loaded = Date.now();
      summary = manager() ? await api('callbacks/summary?days=30') : null;
    }
    function metrics() {
      const open = views.filter(v => v.item.state === 'open'), late = open.filter(v => v.overdue);
      const items = [[open.length, 'Pedidos abertos', 'Aguardando ligação ou resultado'], [late.length, 'Atrasados', 'Prazo de ligação vencido'],
        [open.filter(v => v.item.agentId === ctx.session().agentId).length, 'Meus pedidos', 'Atribuídos a você']];
      if (summary) items.push([summary.created ? Math.round(100 * summary.scheduled / summary.created) + '%' : '—', 'Conversão em 30 dias', `${summary.scheduled} agendaram · ${summary.onAgenda} com horário na agenda`]);
      return items.map(([v, t, s]) => `<article class="metric"><div class="metric-top">${esc(t)}</div><strong>${esc(v)}</strong><small>${esc(s)}</small></article>`).join('');
    }
    function row(v) {
      const c = v.item, s = ctx.session(), canSms = s.sms?.enabled && v.mobile, whats = s.inboxes?.[0];
      const attempts = c.attempts.map(a => `${date(a.at)} · ${esc(results[a.result] || a.result)}${a.note ? ' · ' + esc(a.note) : ''}`).join('<br>');
      const open = c.state === 'open';
      return `<article class="callback-card ${v.overdue ? 'late' : ''}" data-callback="${esc(c.id)}">
        <div class="callback-main"><strong>${esc(c.name)}</strong> <a class="callback-phone" href="tel:+${esc(c.phone)}">${esc(phoneLabel(c.phone))}</a>
          <div class="callback-tags"><span class="pill">${esc(origins[c.origin] || c.origin)}</span>${c.campaign ? `<span class="pill blue">${esc(c.campaign)}</span>` : ''}${c.requests > 1 ? `<span class="pill amber">Pediu ${c.requests}×</span>` : ''}${c.marketingConsent ? '<span class="pill green" title="Autorizou comunicações no formulário">Autorizou contato</span>' : ''}${v.nextAppointment ? `<span class="pill green" title="Horário encontrado na agenda da clínica para este telefone">Na agenda: ${esc(v.nextAppointment)}</span>` : ''}</div>
          ${c.reason ? `<p>${esc(c.reason)}</p>` : ''}
          <small>${open ? (v.overdue ? 'Atrasado · ' : 'Ligar a partir de ') + esc(date(c.dueAt)) + ' · ' + esc(preferred[c.preferred] || '') : 'Concluído em ' + esc(date(c.closedAt))} · ${esc(c.agentId ? agent(c.agentId) : 'Sem responsável')}</small>
          <small class="callback-situation">${esc(v.situation)}${c.outcomeNote ? ' · ' + esc(c.outcomeNote) : ''}</small>
          ${attempts ? `<details><summary>${c.attempts.length} ligação(ões)</summary><small>${attempts}</small></details>` : ''}
        </div>
        <div class="callback-actions">
          ${open ? `<a class="button" href="tel:+${esc(c.phone)}">Ligar</a><button type="button" data-cbaction="attempt">Registrar ligação</button><button type="button" data-cbaction="close">Concluir</button>${!c.agentId ? '<button type="button" data-cbaction="assign">Assumir</button>' : ''}` : '<button type="button" data-cbaction="reopen">Reabrir</button>'}
          ${c.conversationId ? '<button type="button" class="text-button" data-cbaction="conversation">Abrir conversa</button>' : ''}
          ${canSms ? '<button type="button" class="text-button" data-cbaction="sms">Mensagem por SMS</button>' : ''}
          ${whats ? '<button type="button" class="text-button" data-cbaction="whatsapp">Mensagem por WhatsApp</button>' : ''}
        </div></article>`;
    }
    function table(title, list) {
      if (!list?.length) return '';
      return `<h3>${esc(title)}</h3><table class="data-table"><thead><tr><th>Origem</th><th>Pedidos</th><th>Contato feito</th><th>Agendaram</th><th>Na agenda</th><th>Conversão</th><th>1ª ligação (mediana)</th></tr></thead><tbody>${list.map(o => `<tr><td>${esc(origins[o.key] || o.key)}</td><td>${o.created}</td><td>${o.reached}</td><td>${o.scheduled}</td><td>${o.onAgenda}</td><td>${o.conversionRate == null ? '—' : o.conversionRate + '%'}</td><td>${o.medianMinutesToFirstAttempt == null ? '—' : Math.round(o.medianMinutesToFirstAttempt) + ' min'}</td></tr>`).join('')}</tbody></table>`;
    }
    function draw() {
      html('callbackMetrics', metrics());
      document.querySelectorAll('[data-cbfilter]').forEach(b => b.classList.toggle('selected', b.dataset.cbfilter === mode));
      const list = filterCallbacks(views, mode, ctx.session().agentId, $('callbackSearch').value);
      html('callbackRows', list.map(row).join('') || `<p class="muted">${!loaded ? 'Carregando pedidos de retorno…' : mode === 'done' ? 'Nenhum pedido concluído ainda.' : mode === 'late' ? 'Nenhum pedido atrasado. Bom trabalho!' : 'Nenhum pedido de retorno aberto. Quando um paciente escrever "me liga" no WhatsApp ou SMS, ou se cadastrar pelo site, ele aparece aqui.'}</p>`);
      html('callbackSummary', summary ? `<p class="muted">Últimos 30 dias. "Na agenda" confere um horário marcado para o mesmo telefone depois do pedido; não prova que a ligação causou a marcação.</p>${table('Por origem', summary.byOrigin)}${table('Por campanha', summary.byCampaign)}` : '');
      html('callbackLeadHint', ctx.session().leads ? 'Cadastros do site entram aqui automaticamente pelo endereço /webhooks/leads.' : '');
    }
    // Not through run(): page rendering happens while the app's navigation already holds it.
    let loading = null;
    function render() {
      draw();
      if (Date.now() - loaded > 15000 && !loading) loading = load().then(() => { if (ctx.page() === 'callbacks') draw(); }).catch(e => ctx.error(e.message)).finally(() => { loading = null; });
    }
    const find = id => views.find(v => v.item.id === id)?.item;
    async function startConversation(c, sender) {
      const conv = await api('conversations', { sender, contact: c.phone, name: c.name });
      await ctx.refresh(); ctx.showPage('inbox'); await ctx.open(conv.id);
    }
    section.addEventListener('click', e => {
      const f = e.target.closest('[data-cbfilter]'); if (f) { mode = f.dataset.cbfilter; draw(); return; }
      const b = e.target.closest('[data-cbaction]'); if (!b) return;
      const c = find(b.closest('[data-callback]').dataset.callback); if (!c) return;
      const kind = b.dataset.cbaction;
      if (kind === 'attempt' || kind === 'close') {
        action = { id: c.id, version: c.version, kind };
        $('callbackActionTitle').textContent = kind === 'attempt' ? 'Registrar ligação para ' + c.name : 'Concluir pedido de ' + c.name;
        const pairs = Object.entries(kind === 'attempt' ? results : outcomes);
        $('callbackActionResult').innerHTML = pairs.map(([v, n]) => `<option value="${esc(v)}">${esc(n)}</option>`).join('');
        $('callbackActionNote').value = ''; $('callbackActionDialog').showModal(); return;
      }
      run(async () => {
        if (kind === 'assign') { await api(`callbacks/${encodeURIComponent(c.id)}/assign`, { version: c.version, agentId: null }); toast('Pedido atribuído a você.'); }
        else if (kind === 'reopen') { await api(`callbacks/${encodeURIComponent(c.id)}/reopen`, { version: c.version, agentId: null }); toast('Pedido reaberto.'); }
        else if (kind === 'conversation') { ctx.showPage('inbox'); await ctx.open(c.conversationId); return; }
        else if (kind === 'sms') { await startConversation(c, 'sms'); return; }
        else if (kind === 'whatsapp') { await startConversation(c, ctx.session().inboxes[0].sender); return; }
        await load(); draw();
      });
    });
    $('callbackSearch').addEventListener('input', draw);
    $('callbackActionForm').addEventListener('submit', e => {
      e.preventDefault(); const a = action; if (!a) return;
      run(async () => {
        const body = a.kind === 'attempt' ? { version: a.version, result: $('callbackActionResult').value, note: $('callbackActionNote').value }
          : { version: a.version, outcome: $('callbackActionResult').value, note: $('callbackActionNote').value };
        await api(`callbacks/${encodeURIComponent(a.id)}/${a.kind}`, body);
        $('callbackActionDialog').close(); action = null; toast(a.kind === 'attempt' ? 'Ligação registrada.' : 'Pedido concluído.'); await load(); draw();
      });
    });
    $('newCallback').addEventListener('click', () => {
      $('callbackForm').reset(); const due = new Date(Date.now() + 3600000); due.setMinutes(due.getMinutes() - due.getTimezoneOffset());
      $('callbackDue').value = due.toISOString().slice(0, 16); $('callbackDialog').showModal();
    });
    $('callbackForm').addEventListener('submit', e => {
      e.preventDefault();
      run(async () => {
        await api('callbacks', { name: $('callbackName').value, phone: $('callbackPhone').value, reason: $('callbackReason').value, origin: $('callbackOrigin').value,
          campaign: $('callbackCampaign').value, queue: null, preferred: $('callbackPreferred').value, dueAt: $('callbackDue').value ? new Date($('callbackDue').value).toISOString() : null, conversationId: null });
        $('callbackDialog').close(); toast('Pedido de retorno criado.'); await load(); draw();
      });
    });
    // Na conversa: pedir retorno por ligação e continuar no outro canal sem perder o contato.
    const panel = $('contactPanel');
    if (panel) panel.insertAdjacentHTML('beforeend', '<div id="channelActions" class="channel-actions"><strong>Canais e retorno</strong><button type="button" id="askCallback">Agendar ligação de retorno</button><button type="button" id="continueSms" hidden>Continuar por SMS</button><button type="button" id="continueWhatsapp" hidden>Continuar pelo WhatsApp</button><small id="channelActionsHint" class="muted"></small></div>');
    function renderContact() {
      const c = ctx.current(), s = ctx.session(); if (!c || !$('channelActions')) return;
      const sms = c.channel === 'sms';
      $('continueSms').hidden = sms || !s.sms?.enabled || !mobile(c.contact);
      $('continueWhatsapp').hidden = !sms || !s.inboxes?.length;
      $('channelActionsHint').textContent = sms ? 'Atendimento por SMS: somente texto, sem janela de 24h.' : (s.sms?.enabled && !mobile(c.contact) ? 'SMS indisponível: o número não é de celular.' : '');
    }
    if ($('askCallback')) {
      $('askCallback').addEventListener('click', () => run(async () => {
        const c = ctx.current(); if (!c) return;
        await api('callbacks', { name: c.name, phone: c.contact, reason: 'Retorno combinado na conversa', origin: c.channel === 'sms' ? 'sms' : 'whatsapp', campaign: null, queue: c.queue, preferred: 'any', dueAt: null, conversationId: c.id });
        loaded = 0; toast('Ligação de retorno agendada em Retornos e recuperação.');
      }));
      $('continueSms').addEventListener('click', () => run(async () => { const c = ctx.current(); if (c) await startConversation({ phone: c.contact, name: c.name }, 'sms'); }));
      $('continueWhatsapp').addEventListener('click', () => run(async () => { const c = ctx.current(); if (c) await startConversation({ phone: c.contact, name: c.name }, ctx.session().inboxes[0].sender); }));
    }
    return { render, renderContact };
  }
  return { toGsm, smsCount, mobile, filterCallbacks, phoneLabel, smsCard, mount, origins, results, outcomes };
});
