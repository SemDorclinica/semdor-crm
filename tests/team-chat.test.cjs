const test = require('node:test');
const assert = require('node:assert/strict');
const T = require('../src/Clinica.Crm/wwwroot/team-chat.js');

test('mescla a releitura: corrige no lugar, acrescenta e nunca repete', () => {
  const tela = [{ id: 1, text: 'a' }, { id: 2, card: { requestState: 'Aberto' } }];
  const r = T.merge(tela, [{ id: 2, card: { requestState: 'EmAndamento' } }, { id: 3, text: 'c' }]);
  assert.deepEqual(r.map(m => m.id), [1, 2, 3]);
  assert.equal(r[1].card.requestState, 'EmAndamento');
});

test('a lista separa o sistema, os canais e as pessoas', () => {
  const s = T.sections([{ kind: 'direct', key: 'direta:1:2' }, { kind: 'system', key: 'sistema:1' }, { kind: 'channel', key: 'canal:geral' }]);
  assert.equal(s.system[0].key, 'sistema:1');
  assert.equal(s.channels[0].key, 'canal:geral');
  assert.equal(s.people[0].key, 'direta:1:2');
});

const pedido = state => ({ kind: 'pedido', title: 'Pedido à recepção · Remarcar', subtitle: 'de Dra. Helena', summary: [], suggestions: [],
  lines: [{ time: '15:00', title: 'Maria <b>Costa</b>', detail: 'qui, 22/10', badge: state, tone: 'atencao', patientId: 42 }], requestId: 7, requestState: state });

test('o cartão escapa o texto que vem do banco', () => {
  const html = T.renderCard(pedido('Aberto'));
  assert.ok(!html.includes('<b>Costa</b>'));
  assert.ok(html.includes('Maria &lt;b&gt;Costa&lt;/b&gt;'));
});

test('pedido aberto oferece Deixa comigo, Concluir e Não foi possível; encerrado não oferece nada', () => {
  const aberto = T.renderCard(pedido('Aberto'));
  assert.match(aberto, /data-tc-act="take"/);
  assert.match(aberto, /data-tc-act="done"/);
  assert.match(aberto, /data-tc-act="not-done"/);
  assert.match(aberto, /Conversa do paciente/);
  const andamento = T.renderCard(pedido('EmAndamento'));
  assert.doesNotMatch(andamento, /data-tc-act="take"/, 'quem já está com alguém não se assume de novo');
  const feito = T.renderCard(pedido('Concluido'));
  assert.doesNotMatch(feito, /data-tc-act/);
  assert.match(feito, /Concluído/);
});

test('quem não trata o pedido só vê a conversa do paciente', () => {
  const html = T.renderCard(pedido('Aberto'), { canHandle: false });
  assert.doesNotMatch(html, /data-tc-act/);
  assert.match(html, /Conversa do paciente/);
});

test('Não foi possível pede o motivo (campo obrigatório) antes de responder', () => {
  const html = T.renderCard(pedido('Aberto'), { acting: { id: 7, action: 'not-done' } });
  assert.match(html, /data-tc-outcome="7"/);
  assert.match(html, /required/);
  const done = T.renderCard(pedido('Aberto'), { acting: { id: 7, action: 'done' } });
  assert.doesNotMatch(done, /required/, 'concluir aceita desfecho em branco');
});

test('agenda: números, selos com as palavras do balcão e perguntas prontas', () => {
  const html = T.renderCard({ kind: 'agenda', title: 'Sua agenda', subtitle: 'Hoje · qui, 22/10',
    summary: [{ label: 'confirmaram', value: 3, tone: 'ok' }, { label: 'remarcar', value: 1, tone: 'alerta' }],
    lines: [{ time: '15:00', title: 'Mariana', detail: 'Acupuntura', badge: 'Não vem — remarcar', tone: 'alerta', patientId: 9 }],
    suggestions: ['Agenda de amanhã'] });
  assert.match(html, /tone-alerta">Não vem — remarcar/);
  assert.match(html, /data-tc-ask="Agenda de amanhã"/);
  assert.match(html, /data-tc-patient="9"/);
});

test('tom desconhecido vira neutro (o CSS nunca recebe classe inventada)', () => {
  const html = T.renderCard({ kind: 'lista', title: 'x', summary: [{ label: 'y', value: 1, tone: 'roxo" onclick="x' }], lines: [], suggestions: [] });
  assert.match(html, /tone-neutro/);
  assert.doesNotMatch(html, /onclick/);
});
