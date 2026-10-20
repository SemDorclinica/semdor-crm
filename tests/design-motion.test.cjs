const test = require('node:test');
const assert = require('node:assert/strict');
const R = require('../src/Clinica.Crm/wwwroot/reception.js');
const M = require('../src/Clinica.Crm/wwwroot/motion.js');

const n = (id, kind) => ({ id, kind, name: 'Paciente', startsAt: '2026-10-23T17:00:00Z' });

test('o número do sino conta só o que pede ação e ainda não foi visto', () => {
  const list = [n('not-coming:1', 'not-coming'), n('no-answer:2', 'no-answer'), n('confirmed:3', 'confirmed')];
  assert.equal(R.unseen(list, new Set()), 2);
  assert.equal(R.unseen(list, new Set(['not-coming:1'])), 1);
  // abrir o sino vê tudo: o número some, mesmo sem ninguém ter tratado os avisos
  assert.equal(R.unseen(list, new Set(list.map(x => x.id))), 0);
});

test('as abas do sino separam o que pede ação de quem confirmou', () => {
  const t = R.tabs([n('a', 'not-coming'), n('b', 'confirmed'), n('c', 'no-answer')]);
  assert.deepEqual(t.action.map(x => x.id), ['a', 'c']);
  assert.deepEqual(t.confirmed.map(x => x.id), ['b']);
});

test('só o que entrou depois da primeira leitura é novo (nada pisca ao abrir)', () => {
  assert.deepEqual(M.added(null, ['a', 'b']), []);
  assert.deepEqual(M.added(new Set(['a']), ['a', 'b']), ['b']);
});

test('a mesma pessoa tem sempre a mesma cor de avatar', () => {
  assert.equal(M.avatarTone('MJ'), M.avatarTone('MJ'));
  for (const s of ['MJ', 'RL', 'AC', '']) assert.ok(M.avatarTone(s) >= 0 && M.avatarTone(s) < 6);
});
