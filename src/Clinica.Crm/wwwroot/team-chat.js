// O chat da equipe no CRM (out/2026).
//
// O MESMO chat dos apps da clínica — canais, diretas, a conversa com o Sistema SemDor e os pedidos à
// recepção —, num painel que abre por cima de qualquer tela do CRM: a secretária não troca de
// sistema para ler o recado do médico nem para responder a ele. Tudo vem da ponte (rotas
// /api/team/*); aqui só se desenha. O cartão (agenda do dia, pedido) é o mesmo formato que o app
// desenha (CartaoChat), com as mesmas palavras da agenda do balcão.
//
// Relógio: com o painel aberto, a conversa aberta é relida a cada 4 s (só o que mudou); o pulso
// ("chegou algo para mim?") sai a cada 10 s, aberto ou fechado, e é o que acende o número do botão
// "Equipe", o aviso na tela e o som. A lista é relida quando o pulso acha algo e a cada 30 s.
(function (root, factory) {
  const api = factory();
  if (typeof module === 'object' && module.exports) module.exports = api; else root.SemDorTeamChat = api;
})(typeof globalThis !== 'undefined' ? globalThis : this, function () {
  const esc = v => String(v ?? '').replace(/[&<>"']/g, c => ({ '&': '&amp;', '<': '&lt;', '>': '&gt;', '"': '&quot;', "'": '&#39;' }[c]));
  const tz = { timeZone: 'America/Sao_Paulo' };
  const hhmm = iso => iso ? new Date(iso).toLocaleTimeString('pt-BR', { ...tz, hour: '2-digit', minute: '2-digit' }) : '';
  const dayKey = iso => new Date(iso).toLocaleDateString('pt-BR', tz);
  const TONES = new Set(['neutro', 'ok', 'atencao', 'alerta', 'info']);
  const tone = t => TONES.has(t) ? t : 'neutro';
  const STATE = { Aberto: 'Aberto', EmAndamento: 'Em andamento', Concluido: 'Concluído', NaoFeito: 'Não foi possível' };
  const STATE_TONE = { Aberto: 'atencao', EmAndamento: 'info', Concluido: 'ok', NaoFeito: 'alerta' };
  const open = s => s === 'Aberto' || s === 'EmAndamento';

  /** O separador do dia na conversa: "Hoje", "Ontem" ou a data. */
  function dayLabel(iso, now = Date.now()) {
    const k = dayKey(iso);
    if (k === dayKey(now)) return 'Hoje';
    if (k === dayKey(now - 864e5)) return 'Ontem';
    return k;
  }

  /**
   * As mensagens na tela com o que a releitura trouxe: corrigidas no lugar (o cartão do pedido muda
   * de situação assim), novas no fim, sem repetir nenhuma — a mesma regra do app (ChatEquipeRegras.Mesclar).
   */
  function merge(current, incoming) {
    const byId = new Map((current || []).map(m => [m.id, m]));
    for (const m of incoming || []) byId.set(m.id, m);
    return [...byId.values()].sort((a, b) => a.id - b.id);
  }

  /** A ordem da lista: o sistema, os canais e as pessoas (quem tem o que ler sobe). */
  function sections(items) {
    const list = items || [];
    return {
      system: list.filter(i => i.kind === 'system'),
      channels: list.filter(i => i.kind === 'channel'),
      people: list.filter(i => i.kind === 'direct'),
    };
  }

  /**
   * O cartão (agenda, lista, pedido, ajuda) em HTML. <canHandle>: quem vê trata o pedido (Deixa
   * comigo / Concluir / Não foi possível); <acting>: o pedido com o campo do desfecho aberto.
   * Tudo escapado: o texto vem do banco da clínica, mas o CRM não confia em HTML de ninguém.
   */
  function renderCard(card, { canHandle = true, acting = null } = {}) {
    if (!card) return '';
    const state = card.requestState;
    const head = `<div class="tc-card-head"><span class="tc-card-ic tc-ic-${esc(card.kind)}" aria-hidden="true"></span><div class="tc-card-title"><strong>${esc(card.title)}</strong>${card.subtitle ? `<small>${esc(card.subtitle)}</small>` : ''}</div>${state ? `<span class="tc-badge tone-${STATE_TONE[state] || 'neutro'}">${esc(STATE[state] || state)}</span>` : ''}</div>`;
    const summary = (card.summary || []).length ? `<div class="tc-card-figures">${card.summary.map(f => `<span class="tc-figure tone-${tone(f.tone)}"><b>${esc(f.value)}</b> ${esc(f.label)}</span>`).join('')}</div>` : '';
    const lines = (card.lines || []).length ? `<ul class="tc-card-lines">${card.lines.map(l => `<li class="tc-line">${l.time ? `<span class="tc-line-time">${esc(l.time)}</span>` : ''}<span class="tc-line-body"><b>${esc(l.title)}</b>${l.detail ? `<small>${esc(l.detail)}</small>` : ''}</span>${l.badge && !state ? `<span class="tc-badge tone-${tone(l.tone)}">${esc(l.badge)}</span>` : ''}${l.patientId && !state ? `<button type="button" class="tc-mini" data-tc-patient="${esc(l.patientId)}" data-tc-name="${esc(l.title)}" title="Abrir a conversa de ${esc(l.title)}" aria-label="Abrir a conversa de ${esc(l.title)}">Conversa</button>` : ''}</li>`).join('')}</ul>` : '';
    const footer = card.footer ? `<p class="tc-card-foot">${esc(card.footer)}</p>` : '';
    let actions = '';
    if (card.requestId && open(state)) {
      const first = card.lines?.[0];
      const patient = first?.patientId ? `<button type="button" class="small-button" data-tc-patient="${esc(first.patientId)}" data-tc-name="${esc(first.title)}">Conversa do paciente</button>` : '';
      if (canHandle && acting?.id === card.requestId) {
        const done = acting.action === 'done';
        actions = `<form class="tc-outcome" data-tc-outcome="${esc(card.requestId)}" data-tc-action="${esc(acting.action)}"><label>${done ? 'O que foi feito? (vai para quem pediu)' : 'Por que não foi possível? (vai para quem pediu)'}<textarea rows="2" maxlength="2000" ${done ? '' : 'required'} placeholder="${done ? 'Ex.: remarcada para ter, 27/10 às 9h' : 'Ex.: a paciente não atendeu; deixei recado por SMS'}"></textarea></label><div class="tc-actions"><button type="button" class="small-button" data-tc-cancel>Voltar</button><button type="submit" class="small-button primary">${done ? 'Concluir pedido' : 'Enviar resposta'}</button></div></form>`;
      } else if (canHandle) {
        actions = `<div class="tc-actions">${state === 'Aberto' ? `<button type="button" class="small-button" data-tc-act="take" data-tc-request="${esc(card.requestId)}">Deixa comigo</button>` : ''}<button type="button" class="small-button primary" data-tc-act="done" data-tc-request="${esc(card.requestId)}">Concluir</button><button type="button" class="small-button" data-tc-act="not-done" data-tc-request="${esc(card.requestId)}">Não foi possível</button>${patient}</div>`;
      } else if (patient) actions = `<div class="tc-actions">${patient}</div>`;
    }
    const chips = (card.suggestions || []).length ? `<div class="tc-chips" role="group" aria-label="Perguntas prontas">${card.suggestions.map(s => `<button type="button" class="tc-chip" data-tc-ask="${esc(s)}">${esc(s)}</button>`).join('')}</div>` : '';
    return `<div class="tc-card tc-kind-${esc(card.kind)}${state ? ' tc-state-' + esc(state.toLowerCase()) : ''}">${head}${summary}${lines}${footer}${actions}${chips}</div>`;
  }

  const SUGGESTIONS = ['Minha agenda de hoje', 'Agenda de amanhã', 'Quem não confirmou', 'Quem pediu para remarcar', 'Pedidos'];

  function mount(ctx) {
    const { $, api, toast, icon, openPatient } = ctx;
    let enabled = false, isOpen = false, panel = null, convo = null, key = null, messages = [], readAt = null, last = 0,
      pulseLast = 0, acting = null, busy = false, lastPanel = 0, loadedPanel = false, failure = '', sound = true, gen = 0;
    try { sound = localStorage.getItem('semdor.team.sound') !== '0'; } catch { /* sem armazenamento: com som */ }

    const button = () => $('teamChatButton');
    function badge(n) {
      const b = $('teamCount'), btn = button(); if (!b || !btn) return;
      b.textContent = n > 99 ? '99+' : n; b.hidden = !n;
      btn.title = n ? `Equipe — ${n} não lida(s)` : 'Equipe — chat da clínica';
      btn.setAttribute('aria-label', btn.title);
    }

    function build() {
      const el = document.createElement('aside');
      el.id = 'teamPanel'; el.className = 'team-panel'; el.hidden = true;
      el.setAttribute('aria-label', 'Chat da equipe');
      el.innerHTML = `<header class="tc-head"><strong>Equipe</strong><small id="tcOnline"></small><span class="grow"></span>
        <button type="button" class="icon-button" id="tcSound" aria-pressed="true" title="Som dos avisos" aria-label="Som dos avisos"></button>
        <button type="button" class="icon-button" id="tcClose" title="Fechar (Esc)" aria-label="Fechar o chat da equipe">${icon('x')}</button></header>
        <div class="tc-body"><nav class="tc-list" id="tcList" aria-label="Conversas da equipe"></nav>
        <section class="tc-convo" id="tcConvo" aria-live="polite"></section></div>`;
      document.body.appendChild(el);
      return el;
    }

    function drawSound() { const b = $('tcSound'); if (!b) return; b.innerHTML = icon(sound ? 'bell' : 'x'); b.setAttribute('aria-pressed', String(sound)); b.title = sound ? 'Som dos avisos ligado' : 'Som dos avisos desligado'; }

    function item(i) {
      const av = i.kind === 'system' ? `<span class="tc-av tc-av-system" aria-hidden="true">${icon('calendar')}</span>`
        : i.kind === 'channel' ? '<span class="tc-av tc-av-hash" aria-hidden="true">#</span>'
        : `<span class="tc-av" aria-hidden="true">${esc(i.initials || '?')}<i class="tc-pres ${esc(i.presence)}"></i></span>`;
      return `<button type="button" class="tc-item ${i.key === key ? 'is-current' : ''} ${i.unread ? 'has-unread' : ''}" data-tc-open="${esc(i.key)}" ${i.key === key ? 'aria-current="true"' : ''} title="${esc(i.subtitle)}">
        ${av}<span class="tc-item-text"><b>${esc(i.title)}</b><small>${esc(i.preview || i.subtitle || '')}</small></span>${i.unread ? `<span class="tc-count">${i.unread > 99 ? '99+' : i.unread}</span>` : ''}</button>`;
    }

    function drawList() {
      const box = $('tcList'); if (!box) return;
      if (!loadedPanel) { box.innerHTML = `<p class="tc-muted">${esc(failure || 'Carregando…')}</p>`; return; }
      const s = sections(ctx.panel?.items);
      box.innerHTML = s.system.map(item).join('') + (s.channels.length ? '<div class="tc-group">Canais</div>' + s.channels.map(item).join('') : '')
        + (s.people.length ? '<div class="tc-group">Pessoas</div>' + s.people.map(item).join('') : '');
      $('tcOnline').textContent = ctx.panel ? `${ctx.panel.online} online` : '';
    }

    function message(m, prevDay) {
      const day = dayLabel(m.sentAt), sep = day !== prevDay ? `<div class="tc-day"><span>${esc(day)}</span></div>` : '';
      const av = m.fromSystem ? `<span class="tc-av tc-av-system" aria-hidden="true">${icon('calendar')}</span>` : m.mine ? '' : `<span class="tc-av" aria-hidden="true">${esc(m.initials)}</span>`;
      const attach = [m.patientName && `Paciente: ${m.patientName} (abre no app)`, m.documentLabel && `${m.documentLabel} (abre no app)`, m.fileName && `Arquivo: ${m.fileName} (abre no app)`].filter(Boolean)
        .map(t => `<span class="tc-attach">${esc(t)}</span>`).join('');
      const body = m.card ? renderCard(m.card, { canHandle: true, acting })
        : `<div class="tc-bubble">${esc(m.text)}${m.truncated ? ` <button type="button" class="tc-link" data-tc-full="${m.id}">Ver inteiro</button>` : ''}</div>`;
      return `${sep}<div class="tc-msg ${m.mine ? 'is-mine' : ''} ${m.mentionsMe ? 'mentions-me' : ''}" data-mid="tc${m.id}">${av}<div class="tc-msg-body">
        <div class="tc-who">${esc(m.mine ? 'Você' : m.authorName)}<span>${esc(hhmm(m.sentAt))}${m.editedAt ? ' · (editada)' : ''}</span></div>${body}${attach}${m.mine && m.readBy ? `<span class="tc-read">✓✓ ${esc(m.readBy)}</span>` : ''}</div></div>`;
    }

    /** A conversa inteira (cabeçalho, mensagens, campo) — só ao abrir: escrever não pode perder o foco a cada releitura. */
    function drawConvo(scroll) {
      const box = $('tcConvo'); if (!box) return;
      if (!convo) { box.innerHTML = '<div class="tc-empty"><strong>Escolha uma conversa</strong><small>O Sistema SemDor responde a agenda do dia, quem confirmou e os pedidos à recepção.</small></div>'; return; }
      const system = key?.startsWith('sistema:');
      box.innerHTML = `<div class="tc-convo-head">${system ? `<span class="tc-av tc-av-system" aria-hidden="true">${icon('calendar')}</span>` : ''}<div><strong id="tcTitle">${esc(convo.title)}</strong><small id="tcSubtitle">${esc(convo.subtitle || '')}</small></div></div>
        <div class="tc-messages" id="tcMessages" role="log" aria-label="Mensagens"></div><div class="tc-typing" id="tcTyping" hidden></div>
        ${convo.loading ? '' : convo.readOnly ? '<p class="tc-muted tc-readonly">Esta pessoa saiu da equipe: a conversa fica para leitura.</p>' : `<form class="tc-input" id="tcForm">
          ${system ? `<div class="tc-chips tc-chips-row" role="group" aria-label="Perguntas prontas">${SUGGESTIONS.map(s => `<button type="button" class="tc-chip" data-tc-ask="${esc(s)}">${esc(s)}</button>`).join('')}</div>` : ''}
          <label class="sr-only" for="tcText">Mensagem</label><textarea id="tcText" rows="2" maxlength="8000" placeholder="${system ? 'Pergunte: agenda de amanhã, quem não confirmou, pedidos…' : 'Escreva para ' + esc(convo.title) + '…'}"></textarea>
          <div class="tc-input-foot"><small>Enter envia · Shift+Enter quebra a linha${system ? '' : ' · anexos e laudos vão pelo app'}</small><button type="submit" id="tcSend" class="primary small-button">${icon('send')}Enviar</button></div></form>`}`;
      drawMessages(true);
    }

    /** Só as mensagens (e o "escrevendo"): a releitura de 4 s não mexe no campo de quem está digitando. */
    function drawMessages(scroll) {
      const m = $('tcMessages'); if (!m || !convo) return;
      const system = key?.startsWith('sistema:');
      const atEnd = m.scrollHeight - m.scrollTop - m.clientHeight < 60;
      let prev = null;
      const list = messages.map(x => { const h = message(x, prev); prev = dayLabel(x.sentAt); return h; }).join('');
      const welcome = system && !messages.length ? '<div class="tc-empty"><strong>Pergunte ao sistema da clínica</strong><small>A agenda com quem confirmou, quem pediu para remarcar e quem já chegou — e os pedidos da equipe. As respostas vêm dos dados da agenda; nada sai da clínica.</small></div>' : '';
      const markup = welcome + list;
      if (m._markup !== markup) { if (window.SemDorMorph) window.SemDorMorph.morph(m, markup); else m.innerHTML = markup; m._markup = markup; }
      const ty = $('tcTyping'); if (ty) { ty.hidden = !convo.typing?.length; ty.textContent = convo.typing?.length ? `${convo.typing.join(' e ')} ${convo.typing.length === 1 ? 'está' : 'estão'} escrevendo…` : ''; }
      const sub = $('tcSubtitle'); if (sub) sub.textContent = convo.subtitle || '';
      const sendBtn = $('tcSend'); if (sendBtn) sendBtn.disabled = busy;
      if (scroll || atEnd) m.scrollTop = m.scrollHeight;
    }

    async function loadPanel() {
      try { ctx.panel = await api('team/panel'); loadedPanel = true; failure = ''; lastPanel = Date.now(); badge(ctx.panel.unread); }
      catch (e) { if (!loadedPanel) failure = e.message || 'O chat da equipe não respondeu agora.'; }
      if (isOpen) drawList();
    }

    async function openConversation(k) {
      const g = ++gen; key = k; acting = null; convo = { title: 'Abrindo…', subtitle: '', loading: true }; messages = []; drawList(); drawConvo(true);
      try {
        const c = await api('team/open', { conversation: k });
        if (g !== gen) return;
        convo = c; messages = c.messages || []; last = messages.length ? messages[messages.length - 1].id : 0; readAt = c.readAt;
        const it = ctx.panel?.items?.find(i => i.key === k); if (it && it.unread) { ctx.panel.unread = Math.max(0, ctx.panel.unread - it.unread); it.unread = 0; badge(ctx.panel.unread); }
        drawList(); drawConvo(true); $('tcText')?.focus();
      } catch (e) { if (g === gen) { convo = { title: 'Não foi possível abrir', subtitle: e.message, loading: true }; drawConvo(true); } }
    }

    async function reread() {
      if (!isOpen || !key || !convo?.key) return;
      const g = gen;
      try {
        const u = await api('team/update', { conversation: key, after: last, editedSince: readAt });
        if (g !== gen) return;
        readAt = u.readAt; convo.typing = u.typing; if (u.subtitle) convo.subtitle = u.subtitle;
        if ((u.messages || []).length) { messages = merge(messages, u.messages); last = Math.max(last, ...u.messages.map(m => m.id)); }
        // Com o campo do desfecho aberto, a tela espera: redesenhar apagaria o que a pessoa escreve.
        if (!acting) drawMessages(false);
      } catch { /* a próxima batida tenta de novo */ }
    }

    function beep(kind) {
      if (!sound) return;
      try {
        const A = window.AudioContext || window.webkitAudioContext; if (!A) return;
        const a = new A(), o = a.createOscillator(), g = a.createGain();
        o.frequency.value = kind === 'request' ? 520 : 880; g.gain.value = 0.06;
        o.connect(g); g.connect(a.destination); o.start(); o.stop(a.currentTime + (kind === 'request' ? 0.25 : 0.12));
      } catch { /* sem som não é falha */ }
    }

    async function pulse() {
      try {
        const p = await api('team/pulse', { after: pulseLast });
        const first = pulseLast === 0; pulseLast = Math.max(pulseLast, p.last);
        if (first || !(p.news || []).length) return;
        const visible = p.news.filter(n => !(isOpen && n.conversation === key));
        if (visible.length) {
          const n = visible[visible.length - 1];
          const loud = visible.find(x => x.sound);
          toast(`${n.author} · ${n.title}: ${n.preview}`);
          if (loud) beep(loud.sound);
          if (loud && 'Notification' in window && Notification.permission === 'granted' && document.hidden)
            new Notification('SemDor · ' + n.title, { body: n.author + ': ' + n.preview, tag: 'team-' + n.id });
        }
        await loadPanel();
        if (p.news.some(n => n.sound === 'request')) ctx.onRequest?.();
      } catch { /* sem ponte agora: o número fica como estava */ }
    }

    async function send(text) {
      const t = String(text || '').trim(); if (!t || !key || busy) return;
      busy = true;
      try {
        await api('team/send', { conversation: key, text: t });
        const box = $('tcText'); if (box) box.value = '';
        await reread();
      } catch (e) { toast(e.message || 'A mensagem não saiu.'); }
      finally { busy = false; drawMessages(true); }
    }

    async function ask(question) {
      const me = ctx.panel?.items?.find(i => i.kind === 'system')?.key;
      if (me && key !== me) await openConversation(me);
      await send(question);
    }

    async function act(id, action, outcome) {
      try {
        await api('team/requests/' + id, { action, outcome: outcome || null });
        acting = null; toast(action === 'take' ? 'Pedido com você.' : action === 'done' ? 'Pedido concluído. Quem pediu já recebeu a resposta.' : 'Resposta enviada a quem pediu.');
        await reread(); drawMessages(false); ctx.onRequest?.();
      } catch (e) { toast(e.message || 'O pedido não foi atualizado.'); }
    }

    function setOpen(next, target) {
      if (!enabled) return;
      isOpen = next; panel.hidden = !next; document.body.classList.toggle('team-open', next);
      button()?.setAttribute('aria-expanded', String(next));
      if (next) {
        drawSound(); drawList(); drawConvo(true);
        loadPanel().then(() => {
          const k = target || key || ctx.panel?.items?.find(i => i.unread)?.key || ctx.panel?.items?.find(i => i.kind === 'system')?.key;
          if (k && (k !== key || !convo?.key)) openConversation(k);
        });
      }
    }

    let started = false;
    function start(session) {
      enabled = !!session?.teamChat;
      const btn = button(); if (btn) btn.hidden = !enabled;
      if (!enabled) { if (isOpen) setOpen(false); return; }
      // Entrar de novo (sair e entrar com outra pessoa) não liga outro relógio: zera o que era da anterior.
      if (started) { key = null; convo = null; messages = []; pulseLast = 0; loadedPanel = false; ctx.panel = null; badge(0); loadPanel().then(pulse); return; }
      started = true;
      panel = panel || build();
      btn.addEventListener('click', e => { e.stopPropagation(); setOpen(!isOpen); });
      panel.addEventListener('click', e => {
        const t = e.target;
        if (t.closest('#tcClose')) return setOpen(false);
        if (t.closest('#tcSound')) { sound = !sound; try { localStorage.setItem('semdor.team.sound', sound ? '1' : '0'); } catch { } return drawSound(); }
        const o = t.closest('[data-tc-open]'); if (o) return openConversation(o.dataset.tcOpen);
        const q = t.closest('[data-tc-ask]'); if (q) return ask(q.dataset.tcAsk);
        const a = t.closest('[data-tc-act]');
        if (a) { const id = Number(a.dataset.tcRequest); if (a.dataset.tcAct === 'take') return act(id, 'take'); acting = { id, action: a.dataset.tcAct }; drawMessages(false); panel.querySelector('.tc-outcome textarea')?.focus(); return; }
        if (t.closest('[data-tc-cancel]')) { acting = null; return drawMessages(false); }
        const p = t.closest('[data-tc-patient]'); if (p) { setOpen(false); return openPatient(Number(p.dataset.tcPatient), p.dataset.tcName || ''); }
        const f = t.closest('[data-tc-full]');
        if (f) api('team/text/' + f.dataset.tcFull).then(r => { const m = messages.find(x => x.id === Number(f.dataset.tcFull)); if (m) { m.text = r.text; m.truncated = false; drawMessages(false); } }).catch(e => toast(e.message));
      });
      panel.addEventListener('submit', e => {
        e.preventDefault();
        const o = e.target.closest('[data-tc-outcome]');
        if (o) return act(Number(o.dataset.tcOutcome), o.dataset.tcAction, o.querySelector('textarea').value);
        if (e.target.id === 'tcForm') send($('tcText')?.value);
      });
      panel.addEventListener('keydown', e => {
        if (e.key === 'Enter' && !e.shiftKey && e.target.id === 'tcText') { e.preventDefault(); send(e.target.value); }
      });
      document.addEventListener('keydown', e => { if (e.key === 'Escape' && isOpen && !document.querySelector('dialog[open]')) setOpen(false); });
      setInterval(() => { if (isOpen && !document.hidden) reread(); }, 4000);
      setInterval(() => { if (!document.hidden || !isOpen) pulse(); if (isOpen && Date.now() - lastPanel > 30000) loadPanel(); }, 10000);
      loadPanel().then(pulse);
    }

    return { start, open: (target) => setOpen(true, target), close: () => setOpen(false), enabled: () => enabled };
  }

  return { merge, sections, renderCard, dayLabel, SUGGESTIONS, mount };
});
