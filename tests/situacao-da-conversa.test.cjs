const test = require('node:test');
const assert = require('node:assert/strict');
const S = require('../src/Clinica.Crm/wwwroot/situacao-da-conversa.js');

const agora = Date.parse('2026-12-01T15:00:00Z');
const horas = h => new Date(agora - h * 3600000).toISOString();

test('a situação vem do servidor quando ele manda; sem ela, a tela calcula a mesma regra', () => {
  assert.equal(S.de({ inboxState: 'resolved', lastIncoming: horas(30) }, agora), 'resolved');
  assert.equal(S.de({ resolvedAt: horas(1), lastIncoming: horas(30) }, agora), 'resolved');
  assert.equal(S.de({ channel: 'whatsapp', lastIncoming: horas(25) }, agora), 'window-closed');
  assert.equal(S.de({ channel: 'whatsapp', lastIncoming: horas(23) }, agora), 'attend');
  assert.equal(S.de({ channel: 'sms', lastIncoming: horas(90) }, agora), 'attend', 'SMS não tem janela de 24 h');
});

test('as abas contam cada conversa uma vez só', () => {
  const n = S.contar([{ resolvedAt: horas(1) }, { lastIncoming: horas(30) }, { lastIncoming: horas(2) }, { lastIncoming: horas(3) }], agora);
  assert.deepEqual(n, { attend: 2, resolved: 1, 'window-closed': 1 });
});

test('os tiques: relógio enquanto não há confirmação, inclusive no incerto; ✓, ✓✓, lida; falha só no failed', () => {
  assert.equal(S.tique('sending'), 'clock');
  assert.equal(S.tique('uncertain'), 'clock');
  assert.equal(S.tique('accepted'), 'one');
  assert.equal(S.tique('delivered'), 'two');
  assert.equal(S.tique('seen'), 'read');
  assert.equal(S.tique('failed'), 'failed');
  assert.equal(S.frase('uncertain'), 'Aguardando confirmação');
});

test('o aviso vermelho com Reenviar só na falha definitiva e até alguém reenviar', () => {
  const falhou = { id: 'a', direction: 'out', status: 'failed' };
  assert.equal(S.mostraFalha(falhou, { messages: [falhou] }), true);
  assert.equal(S.mostraFalha({ id: 'b', direction: 'out', status: 'uncertain' }, { messages: [] }), false);
  assert.equal(S.mostraFalha(falhou, { messages: [falhou, { id: 'c', direction: 'out', status: 'accepted', retryOf: 'a' }] }), false);
});

test('Resolvido conclui a conversa: a aba Resolvidos mostra as concluídas; as outras abas, só as abertas', () => {
  const resolvidaConcluida = { inboxState: 'resolved', closed: true };
  const encerradaPorInatividade = { inboxState: 'window-closed', closed: true };
  assert.equal(S.naAba(resolvidaConcluida, 'resolved', agora), true);
  assert.equal(S.naAba(encerradaPorInatividade, 'window-closed', agora), false);
  assert.deepEqual(S.contar([resolvidaConcluida, encerradaPorInatividade, { inboxState: 'attend' }], agora), { attend: 1, resolved: 1, 'window-closed': 0 });
});

test('o selo diz Agendado quando a resolução foi marcar horário', () => {
  assert.equal(S.selo({ inboxState: 'resolved', resolvedReason: 'scheduled' }, agora), 'Agendado');
  assert.equal(S.selo({ inboxState: 'resolved' }, agora), 'Resolvido');
  assert.equal(S.selo({ inboxState: 'window-closed' }, agora), 'Janela fechada');
  assert.equal(S.selo({ inboxState: 'attend' }, agora), null);
});

test('a trava da conversa: só a que vale agora; vencida some sem esperar a releitura', () => {
  const lock = { agentId: 'ana', name: 'Ana', until: '2026-12-01T15:10:00Z' };
  assert.equal(S.trava({ lock }, agora), lock);
  assert.equal(S.trava({ lock }, Date.parse('2026-12-01T15:10:00Z')), null, 'na hora em que libera, já não trava');
  assert.equal(S.trava({ lock: null }, agora), null);
  assert.equal(S.trava(null, agora), null);
});

test('a frase da trava é a do servidor: hora de Brasília, arredondada para cima', () => {
  assert.equal(S.fraseDaTrava({ name: 'Ana', until: '2026-12-01T17:32:01Z' }), 'Ana está respondendo esta conversa. Libera às 14:33 se parar de responder.');
  assert.equal(S.fraseDaTrava({ name: 'Ana do balcão', until: '2026-12-01T17:32:00Z' }), 'Ana está respondendo esta conversa. Libera às 14:32 se parar de responder.');
  assert.equal(S.fraseDaTrava({ name: '  ', until: '2026-12-01T17:32:00Z' }), 'Outra pessoa da equipe está respondendo esta conversa. Libera às 14:32 se parar de responder.');
  assert.equal(S.horaDaTrava({ until: '2026-12-01T17:32:00Z' }), '14:32');
});
