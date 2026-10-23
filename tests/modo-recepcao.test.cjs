'use strict';
const test = require('node:test');
const assert = require('node:assert/strict');
const M = require('../src/Clinica.Crm/wwwroot/modo-recepcao.js');

function janela(url, guardado = null) {
  const u = new URL(url);
  const store = new Map(guardado ? [['semdor.modo', guardado]] : []);
  const classes = new Set();
  const w = {
    location: { search: u.search, hash: u.hash, pathname: u.pathname },
    sessionStorage: { getItem: k => store.get(k) ?? null, setItem: (k, v) => store.set(k, v) },
    document: { documentElement: { classList: { add: c => classes.add(c) } } },
    history: { replaceState: (_s, _t, novo) => { w.trocou = novo; } },
    addEventListener: () => {},
    classes, store
  };
  return w;
}

test('o modo liga pela URL e continua ligado na mesma aba', () => {
  assert.equal(M.ativo('?modo=recepcao', null), true);
  assert.equal(M.ativo('', 'recepcao'), true);
  assert.equal(M.ativo('?modo=outro', null), false);
  const w = janela('https://crm.exemplo/?modo=recepcao');
  assert.equal(M.iniciar(w).ligado, true);
  assert.ok(w.classes.has('modo-recepcao'));
  assert.equal(w.store.get('semdor.modo'), 'recepcao');
});

test('fora do modo Recepção nada muda (celular, navegador comum)', () => {
  const w = janela('https://crm.exemplo/#inbox');
  const e = M.iniciar(w);
  assert.equal(e.ligado, false); assert.equal(e.bilhete, null);
  assert.equal(w.classes.size, 0); assert.equal(w.trocou, undefined);
  assert.equal(M.oculta('relationship', false), false);
});

test('o bilhete sai da barra de endereço na hora', () => {
  const w = janela('https://crm.exemplo/?modo=recepcao#entrada=abc.def%2Bg');
  const e = M.iniciar(w);
  assert.equal(e.bilhete, 'abc.def+g');
  assert.equal(w.trocou, '/?modo=recepcao');
});

test('no modo Recepção, Agenda, Meu dia e Relacionamento levam às conversas', () => {
  for (const p of ['clinic', 'today', 'relationship']) assert.equal(M.oculta(p, true), true);
  for (const p of ['inbox', 'contacts', 'recall', 'dispatches', 'settings']) assert.equal(M.oculta(p, true), false);
});

test('entrar troca o bilhete uma vez só e devolve a frase da recusa', async () => {
  const chamadas = [];
  const fetchFn = async (url, o) => {
    chamadas.push([url, o?.body, o?.headers?.['X-CSRF-TOKEN']]);
    if (url === '/api/session') return { json: async () => ({ csrf: 'tok' }) };
    return { ok: false, json: async () => ({ error: 'Bilhete vencido.' }) };
  };
  const estado = { ligado: true, bilhete: 'b1' };
  assert.equal(await M.entrar(estado, fetchFn), 'Bilhete vencido.');
  assert.deepEqual(chamadas[1], ['/api/login/ticket', JSON.stringify({ ticket: 'b1' }), 'tok']);
  assert.equal(estado.bilhete, null);
  assert.equal(await M.entrar(estado, fetchFn), null);
  assert.equal(chamadas.length, 2);
});

test('entrar sem rede não trava a tela: cai no login de sempre', async () => {
  const r = await M.entrar({ bilhete: 'x' }, async () => { throw new Error('offline'); });
  assert.equal(r, M.recusa);
});

// Fase 2: o pedido "Escrever no WhatsApp" da Recepção.
const abrir = p => '#entrada=b1&abrir=' + encodeURIComponent(JSON.stringify(p));

test('o pedido traz telefone, nome, ficha e texto, e recusa o que não serve', () => {
  assert.deepEqual(M.pedido(abrir({ telefone: '(22) 99942-2253', nome: 'Maria', paciente: 7, texto: 'Olá' })),
    { telefone: '22999422253', nome: 'Maria', paciente: 7, texto: 'Olá' });
  assert.equal(M.pedido(abrir({ telefone: '123' })), null);
  assert.equal(M.pedido('#abrir=%7Bquebrado'), null);
  assert.equal(M.pedido(abrir({ telefone: '5522999422253', paciente: -1 })).paciente, null);
  assert.equal(M.pedido(abrir({ telefone: '5522999422253' })).nome, 'Paciente');
});

function janelaComEventos(url) {
  const w = janela(url); const ouvintes = [];
  w.addEventListener = (tipo, fn) => { if (tipo === 'hashchange') ouvintes.push(fn); };
  w.trocarFragmento = hash => { w.location.hash = hash; let parou = false; ouvintes.forEach(fn => fn({ stopImmediatePropagation: () => { parou = true; } })); return parou; };
  return w;
}

test('o pedido que chega com a página aberta entra, relê a sessão e abre a conversa uma vez', async () => {
  const w = janelaComEventos('https://crm.exemplo/?modo=recepcao');
  const estado = M.iniciar(w);
  const fetchFn = async url => url === '/api/session' ? { json: async () => ({ csrf: 't' }) } : { ok: true, json: async () => ({}) };
  const chamadas = [];
  M.ligar(estado, fetchFn, async x => chamadas.push(x));
  const parou = w.trocarFragmento(abrir({ telefone: '22999422253', nome: 'Maria' }));
  await new Promise(r => setTimeout(r, 0)); await new Promise(r => setTimeout(r, 0));
  assert.equal(parou, true); // o roteador do app.js não vê "#entrada=…"
  assert.equal(w.trocou, '/?modo=recepcao');
  assert.equal(chamadas.length, 1);
  assert.equal(chamadas[0].entrou, true);
  assert.equal(chamadas[0].pedido.telefone, '22999422253');
  assert.equal(estado.pedido, null);
});

test('fragmento de rota comum segue para o roteador do app', () => {
  const w = janelaComEventos('https://crm.exemplo/?modo=recepcao');
  M.iniciar(w);
  assert.equal(w.trocarFragmento('#inbox'), false);
});
