'use strict';
// Operates only on records already authorized and returned by the server.
((root) => {
  const normalize = value => String(value ?? '').normalize('NFD').replace(/[\u0300-\u036f]/g, '').toLowerCase();
  function textMatches(text, query, phone = '') {
    const haystack = normalize(text), digits = String(phone ?? '').replace(/\D/g, '');
    return normalize(query).trim().split(/\s+/).filter(Boolean).every(term =>
      haystack.includes(term) || /^[+\d().-]+$/.test(term) && /\d/.test(term)
        && digits.includes(term.replace(/\D/g, '')));
  }
  const dayKey = value => {
    const d = new Date(value);
    if (!Number.isFinite(d.getTime())) return '';
    const parts = new Intl.DateTimeFormat('en-CA', {timeZone:'America/Sao_Paulo',year:'numeric',month:'2-digit',day:'2-digit'}).formatToParts(d);
    return ['year','month','day'].map(key => parts.find(p => p.type === key).value).join('-');
  };
  function search(records, query, limit = 30) {
    const terms = normalize(query).trim().split(/\s+/).filter(Boolean);
    return records.map((record, order) => {
      const label = normalize(record.label), text = normalize([record.label, record.detail, record.keywords].join(' '));
      const match = textMatches(text, query, record.phone);
      return {record, order, match, score:label === normalize(query).trim() ? 0 : label.startsWith(terms.join(' ')) ? 1 : 2};
    }).filter(r => r.match && (terms.length || r.record.kind === 'page'))
      .sort((a,b) => a.score - b.score || a.order - b.order).slice(0,limit).map(r => r.record);
  }
  function daySummary({conversations = [], tasks = [], appointments = [], agentId, now = Date.now()}) {
    const today = dayKey(now), mine = tasks.filter(t => !t.done && t.agentId === agentId);
    const due = mine.filter(t => dayKey(t.dueAt) && dayKey(t.dueAt) <= today).sort((a,b) => new Date(a.dueAt)-new Date(b.dueAt));
    const waiting = conversations.filter(c => !c.closed && c.waitingSince && Number.isFinite(Date.parse(c.waitingSince)))
      .sort((a,b) => Date.parse(a.waitingSince)-Date.parse(b.waitingSince));
    return {due, overdue:due.filter(t => Date.parse(t.dueAt) < now).length, waiting,
      appointments:appointments.filter(a => a.status === 'scheduled' && dayKey(a.startsAt) === today).sort((a,b)=>Date.parse(a.startsAt)-Date.parse(b.startsAt)),
      mine:conversations.filter(c => !c.closed && c.agentId === agentId).length};
  }
  function nextUnassigned(conversations, {currentId,queue='',sender='',serviceGroup='',topic=''} = {}) {
    return conversations.filter(c => !c.closed && !c.agentId && !c.awaitingMenu && c.attendanceMode !== 'ai' && c.id !== currentId && (!queue || c.queue === queue) && (!sender || c.sender === sender) && (!serviceGroup || c.serviceGroup === serviceGroup) && (!topic || c.receptionTopic === topic))
      .sort((a,b) => (Date.parse(a.waitingSince || a.lastIncoming) || Infinity) - (Date.parse(b.waitingSince || b.lastIncoming) || Infinity))[0] || null;
  }
  function clinicPending(appointments = [], jobs = [], now = Date.now()) {
    const pending = appointments.filter(a => a.status === 'scheduled' && ['pending','notified'].includes(a.confirmation) && Date.parse(a.startsAt) >= now);
    const appointmentKinds = ['reminder','decision','notice','reschedule'];
    const issues = jobs.filter(j => appointmentKinds.includes(j.kind) && ['blocked','uncertain','failed'].includes(j.state));
    const reschedules = jobs.filter(j => j.kind === 'reschedule' && j.state === 'attention');
    return {pending,issues,reschedules};
  }
  function serviceRows(conversations = []) {
    return conversations.flatMap(c => (c.services || []).map(s => ({...c,...s})));
  }
  function reportSelection(services = [], {from='',to='',agentId='',queue=''} = {}) {
    if (from && to && from > to) return [];
    return services.filter(s => {
      const day = dayKey(s.startedAt);
      return day && (!from || day >= from) && (!to || day <= to)
        && (!agentId || s.agentId === agentId) && (!queue || s.queue === queue);
    });
  }
  function responseSummary(services = [], basis = 'elapsed') {
    const field = basis === 'business' ? 'businessResponseSeconds' : 'receptionResponseSeconds';
    const measured = services.filter(s => s.firstReplyAgentId && s.firstReplyAgentId !== 'automation'
      && s.humanReadyAt && s.firstReplyAt && Number.isFinite(Date.parse(s.humanReadyAt))
      && Date.parse(s.firstReplyAt) >= Date.parse(s.humanReadyAt)
      && Number.isFinite(s.receptionResponseSeconds) && s.receptionResponseSeconds >= 0
      && Number.isFinite(s[field]) && s[field] >= 0 && s[field] <= s.receptionResponseSeconds);
    return {count:measured.length,seconds:measured.length ? measured.reduce((sum,s)=>sum+s[field],0)/measured.length : null};
  }
  function relativeTime(value, now = Date.now()) {
    const stamp = Date.parse(value), elapsed = now - stamp;
    if (!Number.isFinite(stamp) || !Number.isFinite(elapsed)) return '—';
    if (elapsed < 60000) return 'Agora';
    const minutes = Math.floor(elapsed / 60000);
    if (minutes < 60) return `há ${minutes} min`;
    const hours = Math.floor(minutes / 60);
    if (hours < 24) return `há ${hours} h`;
    const days = Math.floor(hours / 24);
    if (days < 7) return `há ${days} d`;
    return new Date(stamp).toLocaleDateString('pt-BR', {day:'2-digit',month:'2-digit',timeZone:'America/Sao_Paulo'});
  }
  function conversationLabels(conversation = {}, contact = {}, specialty = '') {
    const labels = [conversation.receptionTopic, specialty, ...(contact.tags || [])];
    const seen = new Set();
    return labels.filter(label => {
      const key = normalize(label || '').trim();
      if (!key || seen.has(key)) return false;
      seen.add(key); return true;
    }).map(label => String(label).trim());
  }
  function labelTone(label) {
    const key = normalize(label || '');
    if (key.includes('psiquiatr')) return 'plum';
    if (key.includes('acupunt')) return 'olive';
    if (key.includes('endocrin')) return 'teal';
    if (key.includes('ginecol')) return 'rose';
    if (key.includes('geriatr')) return 'sage';
    if (key.includes('dor')) return 'amber';
    if (key.includes('bloque')) return 'violet';
    return 'blue';
  }
  const api = {normalize,textMatches,dayKey,search,daySummary,nextUnassigned,clinicPending,serviceRows,reportSelection,responseSummary,relativeTime,conversationLabels,labelTone};
  if (typeof module === 'object' && module.exports) module.exports = api;
  else root.WorkspaceTools = Object.freeze(api);
})(typeof globalThis === 'object' ? globalThis : this);
