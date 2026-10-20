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
test('phone label and SMS channel card', () => {
  assert.equal(C.phoneLabel('5511987654321'), '(11) 98765-4321');
  const esc = s => String(s);
  assert.match(C.smsCard({ sms: { enabled: true, provider: 'Zenvia' } }, [{ channel: 'sms' }], esc), /Configurado · Zenvia/);
  assert.match(C.smsCard({ sms: { enabled: false } }, [], esc), /Não configurado/);
});
