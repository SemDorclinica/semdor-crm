'use strict';
// Canais: contagem e texto do SMS (GSM-7), o cartão do SMS em Canais e, na conversa, continuar
// pelo SMS ou pelo WhatsApp sem perder o contato. As funções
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
  // out/2026: a fila de ligações saiu do produto. Na conversa fica só continuar no outro canal
  // sem perder o contato (SMS ↔ WhatsApp).
  function mount(ctx) {
    const { $, api, run } = ctx;
    async function startConversation(c, sender) {
      const conv = await api('conversations', { sender, contact: c.phone, name: c.name });
      await ctx.refresh(); ctx.showPage('inbox'); await ctx.open(conv.id);
    }
    const panel = $('contactPanel');
    if (panel) panel.insertAdjacentHTML('beforeend', '<div id="channelActions" class="channel-actions"><strong>Canais</strong><button type="button" id="continueSms" hidden>Continuar por SMS</button><button type="button" id="continueWhatsapp" hidden>Continuar pelo WhatsApp</button><small id="channelActionsHint" class="muted"></small></div>');
    function renderContact() {
      const c = ctx.current(), s = ctx.session(); if (!c || !$('channelActions')) return;
      const sms = c.channel === 'sms';
      $('continueSms').hidden = sms || !s.sms?.enabled || !mobile(c.contact);
      $('continueWhatsapp').hidden = !sms || !s.inboxes?.length;
      const hint = sms ? 'Atendimento por SMS: somente texto, sem janela de 24h.' : (s.sms?.enabled && !mobile(c.contact) ? 'SMS indisponível: o número não é de celular.' : '');
      $('channelActionsHint').textContent = hint;
      $('channelActions').hidden = $('continueSms').hidden && $('continueWhatsapp').hidden && !hint;
    }
    if ($('channelActions')) {
      $('continueSms').addEventListener('click', () => run(async () => { const c = ctx.current(); if (c) await startConversation({ phone: c.contact, name: c.name }, 'sms'); }));
      $('continueWhatsapp').addEventListener('click', () => run(async () => { const c = ctx.current(); if (c) await startConversation({ phone: c.contact, name: c.name }, ctx.session().inboxes[0].sender); }));
    }
    return { renderContact };
  }
  return { toGsm, smsCount, mobile, phoneLabel, smsCard, mount };
});
