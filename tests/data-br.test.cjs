const test = require('node:test');
const assert = require('node:assert/strict');
const D = require('../src/Clinica.Crm/wwwroot/data-br.js');

test('"Outro dia" mostra dd/mm/aaaa e devolve aaaa-mm-dd ao filtro', () => {
  assert.equal(D.paraBr('2026-11-25'), '25/11/2026');
  assert.equal(D.paraBr(''), '');
  assert.equal(D.paraIso('25/11/2026'), '2026-11-25');
});

test('data impossível ou incompleta não vira filtro', () => {
  assert.equal(D.paraIso('31/02/2026'), null);
  assert.equal(D.paraIso('25/11/20'), null);
});

test('a máscara põe as barras enquanto a pessoa digita só números', () => {
  assert.equal(D.mascara('2'), '2');
  assert.equal(D.mascara('251'), '25/1');
  assert.equal(D.mascara('25112026'), '25/11/2026');
  assert.equal(D.mascara('25/11/2026999'), '25/11/2026');
});
