const test = require('node:test');
const assert = require('node:assert/strict');
const R = require('../src/Clinica.Crm/wwwroot/reception.js');

const n = (kind, extra = {}) => ({ id: kind + ':1', kind, name: 'Maria José Silva', startsAt: '2026-10-23T17:00:00Z', professional: 'Dra. Ana', ...extra });

test('o sino conta só o que pede ação da recepção', () => {
  assert.equal(R.pending([n('not-coming'), n('no-answer'), n('confirmed')]), 2);
});

test('rascunho para quem não vem pede para remarcar, com dia, hora e quem atende', () => {
  const t = R.draft(n('not-coming'));
  assert.match(t, /^Ola, Maria!/);
  assert.match(t, /23\/10 as 14:00 com Dra\. Ana/);
  assert.match(t, /remarcar/);
});

test('rascunho vai sem acento: SMS com acento custa o triplo', () => {
  for (const k of ['not-coming', 'no-answer', 'confirmed']) assert.doesNotMatch(R.draft(n(k, { name: 'João', professional: 'Dr. Inácio' })), /[^\x00-\x7F]/);
});

test('aviso sem regra não vira mensagem', () => {
  assert.equal(R.draft(n('outro')), '');
});

test('a linha da agenda diz a resposta com a palavra do balcão do Clinica', () => {
  const a = (extra) => ({ status: 'scheduled', answer: '', confirmation: 'pending', ...extra });
  assert.equal(R.rowLabel(R.rowAnswer(a({ answer: 'not-coming' }))), 'Não vem — remarcar');
  assert.equal(R.rowLabel(R.rowAnswer(a({ answer: 'confirmed' }))), 'Confirmou');
  assert.equal(R.rowLabel(R.rowAnswer(a({ confirmation: 'notified' }))), 'Não confirmou');
  // Sem lembrete enviado não há selo; horário cancelado também não.
  assert.equal(R.rowAnswer(a({})), '');
  assert.equal(R.rowAnswer(a({ status: 'Cancelado', answer: 'not-coming' })), '');
});

test('o resumo do dia conta só o que existe, no singular e no plural', () => {
  const a = (extra) => ({ status: 'scheduled', answer: '', confirmation: 'pending', ...extra });
  assert.equal(R.daySummary([a({ answer: 'not-coming' }), a({ confirmation: 'notified' }), a({ confirmation: 'notified' }), a({ answer: 'confirmed' }), a({ answer: 'confirmed' })]),
    '1 não vem · 2 sem resposta · 2 confirmaram');
  assert.equal(R.daySummary([a({})]), '');
});
