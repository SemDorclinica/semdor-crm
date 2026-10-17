'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const R = require('../src/Clinica.Crm/wwwroot/relationship.js');

const row = (list, days, { entry = {}, ...rest } = {}) => ({ entry: { list, patientId: days, name: 'P' + days, phone: '55119999900' + String(days).padStart(2, '0'), days, detail: 'Última sessão', situation: '', insurance: 'Unimed', consent: true, block: '', nextAppointment: null, ...entry }, callbackId: null, ...rest });

test('as faixas são as que a clínica pediu: 15, 20 e 30 dias', () => {
  assert.equal(R.bucketOf(14), null); assert.equal(R.bucketOf(15), '15'); assert.equal(R.bucketOf(19), '15');
  assert.equal(R.bucketOf(20), '20'); assert.equal(R.bucketOf(29), '20'); assert.equal(R.bucketOf(30), '30'); assert.equal(R.bucketOf(200), '30');
});
test('a faixa filtra só a lista de sem vir, do mais recente ao mais antigo', () => {
  const rows = [row('absent', 40), row('absent', 16), row('absent', 22), row('renew', 3)];
  assert.deepEqual(R.filterRows(rows, 'absent', 'all', '').map(r => r.entry.days), [16, 22, 40]);
  assert.deepEqual(R.filterRows(rows, 'absent', '20', '').map(r => r.entry.days), [22]);
  assert.deepEqual(R.filterRows(rows, 'renew', '30', '').map(r => r.entry.days), [3]);
});
test('busca por nome sem acento e por telefone a partir de 4 dígitos', () => {
  const rows = [row('absent', 20, { entry: { name: 'Mônica Souza' } }), row('absent', 21)];
  assert.equal(R.filterRows(rows, 'absent', 'all', 'monica').length, 1);
  assert.equal(R.filterRows(rows, 'absent', 'all', '990021').length, 1);
  assert.equal(R.filterRows(rows, 'absent', 'all', '99').length, 0);
});
test('consulta vencida aparece antes da que ainda vai vencer', () => {
  const rows = [row('renew', 4), row('renew', -6), row('renew', 0)];
  assert.deepEqual(R.filterRows(rows, 'renew', 'all', '').map(r => r.entry.days), [-6, 0, 4]);
  assert.equal(R.daysLabel({ list: 'renew', days: -6 }), 'Venceu há 6 dia(s)');
  assert.equal(R.daysLabel({ list: 'renew', days: 0 }), 'Vence hoje');
});
test('contagem: quem ninguém ligou é quem não tem pedido na fila nem horário', () => {
  const rows = [row('absent', 16), row('absent', 31, { callbackId: 'x' }), row('new-bsv', 2, { entry: { nextAppointment: '2026-10-20T09:00:00-03:00' } })];
  const c = R.counts(rows);
  assert.equal(c.absent, 2); assert.equal(c['new-bsv'], 1); assert.equal(c['15'], 1); assert.equal(c['30'], 1); assert.equal(c.waiting, 1);
});
test('na fila de ligação vence o horário marcado e diz quem está com o pedido', () => {
  assert.equal(R.status(row('absent', 20, { callbackId: 'x', callbackAgent: 'Ana', callbackAttempts: 2 })).text, 'Na fila de ligação · Ana · 2 tentativa(s)');
  assert.equal(R.status(row('absent', 20, { entry: { nextAppointment: 'x' } })).text, 'Horário marcado');
  assert.equal(R.status(row('absent', 20)).text, 'Ninguém ligou ainda');
});
