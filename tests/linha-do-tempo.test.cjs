const test = require('node:test');
const assert = require('node:assert/strict');
const L = require('../src/Clinica.Crm/wwwroot/linha-do-tempo.js');

const t = m => new Date(Date.UTC(2026, 10, 24, 13, m)).toISOString();

test('a ordem é a do servidor: mensagem, nota e evento intercalados pela timeline', () => {
  const c = {
    messages: [{id: 'm1', direction: 'in', at: t(5)}, {id: 'm2', direction: 'out', at: t(7)}],
    notes: [{id: 'n1', at: t(6)}], audit: [{at: t(8), actor: 'Sistema', action: 'Transferiu'}],
    timeline: [{kind: 'message', ref: 'm1'}, {kind: 'note', ref: 'n1'}, {kind: 'message', ref: 'm2'}, {kind: 'event', ref: '0'}]
  };
  assert.deepEqual(L.itens(c).map(x => x.id), ['m1', 'n1', 'm2', 'evento-0']);
  assert.equal(L.itens(c)[3].text, 'Transferiu');
});

test('CRM antigo sem timeline: mensagens e notas por hora', () => {
  const c = {messages: [{id: 'm2', at: t(7)}, {id: 'm1', at: t(5)}], notes: [{id: 'n1', at: t(6)}]};
  assert.deepEqual(L.itens(c).map(x => x.id), ['m1', 'n1', 'm2']);
});

test('abre nas 60 mais recentes e a citada antiga entra na janela', () => {
  const lista = Array.from({length: 150}, (_, i) => ({id: 'm' + i}));
  const j = L.janela(lista);
  assert.equal(j.visiveis.length, 60); assert.equal(j.visiveis[0].id, 'm90'); assert.equal(j.anteriores, 90);
  assert.equal(L.quantasParaVer(lista, 'm10', 60), 140);
  assert.equal(L.quantasParaVer(lista, 'nao-existe', 60), 60);
});

test('figurinha e GIF têm nome na prévia', () => {
  assert.equal(L.rotuloDaMidia({type: 'IMAGE', sticker: true}), 'Figurinha');
  assert.equal(L.rotuloDaMidia({type: 'VIDEO', animated: true}), 'GIF');
  assert.equal(L.rotuloDaMidia({type: 'VIDEO'}), null);
});
