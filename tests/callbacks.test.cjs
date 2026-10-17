'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const C = require('../src/Clinica.Crm/wwwroot/callbacks.js');

test('SMS counter matches the server rule: no accents, 160 per part', () => {
  assert.equal(C.toGsm('Sessão amanhã às 14h — ok'), 'Sessao amanha as 14h - ok');
  assert.deepEqual(C.smsCount('a'.repeat(160)).parts, 1);
  assert.deepEqual(C.smsCount('a'.repeat(161)).parts, 2);
  assert.deepEqual(C.smsCount('ç'.repeat(160)).parts, 1);
  assert.deepEqual(C.smsCount('   ').parts, 0);
});
test('only mobiles can receive SMS', () => {
  assert.equal(C.mobile('5511987654321'), true);
  assert.equal(C.mobile('551133334444'), false);
  assert.equal(C.mobile('447860088970'), true);
  assert.equal(C.mobile('55 11 98765'), false);
});
test('filters: late, mine, done and search by phone digits', () => {
  const now = Date.parse('2026-10-14T15:00:00Z');
  const v = (id, o) => ({ item: { id, name: 'P' + id, reason: '', campaign: '', phone: '55119876500' + id, state: 'open', agentId: null, dueAt: '2026-10-14T16:00:00Z', closedAt: null, ...o } });
  const views = [v('01', { dueAt: '2026-10-14T13:00:00Z' }), v('02', { agentId: 'ana' }), v('03', { state: 'done', closedAt: '2026-10-14T10:00:00Z', campaign: 'Outubro rosa' })];
  assert.deepEqual(C.filterCallbacks(views, 'open', 'ana', '', now).map(x => x.item.id), ['01', '02']);
  assert.deepEqual(C.filterCallbacks(views, 'late', 'ana', '', now).map(x => x.item.id), ['01']);
  assert.deepEqual(C.filterCallbacks(views, 'mine', 'ana', '', now).map(x => x.item.id), ['02']);
  assert.deepEqual(C.filterCallbacks(views, 'done', 'ana', 'outubro', now).map(x => x.item.id), ['03']);
  assert.deepEqual(C.filterCallbacks(views, 'open', 'ana', '650002', now).map(x => x.item.id), ['02']);
});
test('phone label and SMS channel card', () => {
  assert.equal(C.phoneLabel('5511987654321'), '(11) 98765-4321');
  const esc = s => String(s);
  assert.match(C.smsCard({ sms: { enabled: true, provider: 'Infobip' } }, [{ channel: 'sms' }], esc), /Configurado · Infobip/);
  assert.match(C.smsCard({ sms: { enabled: false } }, [], esc), /Não configurado/);
});
