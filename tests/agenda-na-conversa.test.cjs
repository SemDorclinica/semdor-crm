'use strict';
// A agenda dentro da conversa (26/11/2026): as mensagens prontas (os textos do protótipo aprovado) e o que a aba oferece.
// Só dados fictícios.
const { test } = require('node:test'), assert = require('node:assert/strict');
const A = require('../src/Clinica.Crm/wwwroot/agenda-na-conversa.js');
const hoje = '2026-11-26'; // quinta
const iso = (dia, hora) => `${dia}T${hora}:00-03:00`;

test('rótulo do dia: hoje, amanhã e dia da semana com data', () => {
  assert.equal(A.rotuloDoDia('2026-11-26', hoje), 'hoje');
  assert.equal(A.rotuloDoDia('2026-11-27', hoje), 'amanhã');
  assert.equal(A.rotuloDoDia('2026-12-03', hoje), 'qui 03/12');
});

test('hora falada e profissional curto com o artigo certo', () => {
  assert.equal(A.horaFalada(iso('2026-11-27', '14:00')), '14h');
  assert.equal(A.horaFalada(iso('2026-11-27', '08:30')), '8h30');
  assert.equal(A.comQuem('Dra. Helena Duarte'), 'com a Dra. Helena');
  assert.equal(A.comQuem('Dr. Túlio Lins'), 'com o Dr. Túlio');
  assert.equal(A.comQuem('Helena Duarte'), 'com Helena Duarte');
});

test('mensagens prontas: marcar, remarcar, desmarcar e enviar horários', () => {
  assert.equal(A.Mensagens.marcado({ paciente: 'Maria das Graças', servico: 'Acupuntura', inicio: iso('2026-11-27', '10:00'), profissional: 'Dra. Helena Duarte' }, hoje),
    'Pronto, Maria! Marquei acupuntura para amanhã às 10h com a Dra. Helena. Qualquer coisa é só chamar.');
  assert.equal(A.Mensagens.remarcado({ paciente: 'Maria', servico: 'Acupuntura', antes: iso('2026-11-26', '14:00'), inicio: iso('2026-11-28', '10:00'), profissional: 'Dra. Helena Duarte' }, hoje),
    'Pronto, Maria! Sua sessão de acupuntura passou de hoje às 14h para sáb 28/11 às 10h com a Dra. Helena. Qualquer coisa é só chamar.');
  assert.equal(A.Mensagens.desmarcado({ paciente: 'Maria', inicio: iso('2026-12-03', '09:30'), profissional: 'Dr. Marcos Vieira' }, hoje),
    'Maria, desmarquei seu horário de qui 03/12 às 9h30 com o Dr. Marcos. Quando quiser remarcar, é só me chamar por aqui.');
  assert.equal(A.Mensagens.horarios({ paciente: 'Maria', servico: 'Acupuntura', profissional: null, vagas: [
    { inicio: iso('2026-11-26', '16:00'), profissional: 'Dra. Helena Duarte' }, { inicio: iso('2026-11-26', '16:00'), profissional: 'Dr. Túlio Lins' },
    { inicio: iso('2026-11-27', '08:30'), profissional: 'Dra. Helena Duarte' }] }, hoje),
    'Maria, tenho estes horários de acupuntura: hoje às 16h (Dra. Helena), hoje às 16h (Dr. Túlio) ou amanhã às 8h30 (Dra. Helena). Qual fica melhor?');
  assert.equal(A.Mensagens.horarios({ paciente: 'Maria', servico: 'Acupuntura', profissional: 'Dra. Helena Duarte', vagas: [{ inicio: iso('2026-11-27', '08:30') }] }, hoje),
    'Maria, tenho estes horários de acupuntura com a Dra. Helena: amanhã às 8h30. Qual fica melhor?');
});

test('todas as especialidades aparecem, desde que alguém atenda', () => {
  const catalogo = {
    services: [{ code: 'acup', name: 'Acupuntura', requiresSpecialty: false }, { code: 'cons', name: 'Consulta', requiresSpecialty: true }],
    specialties: [{ code: 'dor', name: 'Clínica da dor' }, { code: 'gine', name: 'Ginecologia' }, { code: 'ninguem', name: 'Sem profissional' }],
    professionals: [
      { id: 1, name: 'Dra. Helena', qualifications: [{ serviceCode: 'acup', specialtyCode: null }] },
      { id: 2, name: 'Dr. Marcos', qualifications: [{ serviceCode: 'cons', specialtyCode: 'dor' }] },
      { id: 3, name: 'Dra. Sônia', qualifications: [{ serviceCode: 'cons', specialtyCode: 'gine' }] }]
  };
  const opcoes = A.opcoesDeAtendimento(catalogo);
  assert.deepEqual(opcoes.map(o => o.rotulo), ['Acupuntura', 'Clínica da dor', 'Ginecologia']);
  assert.deepEqual(A.profissionaisDe(catalogo, opcoes[1]).map(p => p.id), [2]);
});

test('vagas de vários profissionais numa lista só, por hora, e agrupadas por dia', () => {
  const vagas = A.juntarVagas([
    { profissional: { id: 1, name: 'Dra. Helena' }, ofertaId: 'o1', inicios: [iso('2026-11-27', '10:00'), iso('2026-11-28', '08:00')] },
    { profissional: { id: 2, name: 'Dr. Túlio' }, ofertaId: 'o2', inicios: [iso('2026-11-27', '09:00')] }]);
  assert.deepEqual(vagas.map(v => v.ofertaId), ['o2', 'o1', 'o1']);
  assert.deepEqual(Object.keys(A.porDia(vagas)), ['2026-11-27', '2026-11-28']);
});
