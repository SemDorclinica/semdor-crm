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

test('as mensagens prontas são as do Clinica (RascunhosDaConversa e AgendaDaConversa, PR #408), palavra por palavra', () => {
  // Os mesmos exemplos de tests/Clinica.Tests/AgendaDaConversaTests.cs (Hoje = quinta 26/11/2026).
  assert.equal(A.Mensagens.marcado({ paciente: 'Maria das Graças', servico: 'Acupuntura', inicio: iso('2026-11-27', '10:00'), profissional: 'Dra. Helena' }, hoje),
    'Pronto, Maria! Marquei a sua acupuntura para amanhã às 10:00 com a Dra. Helena. Qualquer coisa é só chamar.');
  assert.equal(A.Mensagens.remarcado({ paciente: 'Maria', servico: 'Acupuntura', antes: iso('2026-11-26', '14:00'), inicio: iso('2026-11-27', '10:00'), profissional: 'Dra. Helena' }, hoje),
    'Pronto, Maria! A sua acupuntura passou de hoje às 14:00 para amanhã às 10:00 com a Dra. Helena. Qualquer coisa é só chamar.');
  assert.equal(A.Mensagens.desmarcado({ paciente: 'Maria', inicio: iso('2026-11-27', '10:00'), profissional: 'Dra. Helena' }, hoje),
    'Maria, desmarquei o seu horário de amanhã às 10:00 com a Dra. Helena. Quando quiser remarcar, é só me chamar por aqui.');
  const helena = [iso('2026-11-27', '08:30'), iso('2026-11-27', '10:00'), iso('2026-11-30', '14:00'), iso('2026-12-01', '09:00')].map(inicio => ({ inicio, profissional: 'Dra. Helena' }));
  assert.equal(A.Mensagens.horarios({ paciente: 'Maria das Graças', servico: 'Acupuntura', profissional: 'Dra. Helena', vagas: helena }, hoje),
    'Maria, tenho estes horários de acupuntura com a Dra. Helena: amanhã às 08:30, amanhã às 10:00 ou segunda-feira, 30/11 às 14:00. Qual fica melhor?');
  // "Qualquer um": o mesmo horário de dois profissionais é UMA opção; o "(apenas)" do catálogo não vai à paciente.
  const mesmaHora = [{ inicio: iso('2026-11-27', '13:30'), profissional: 'Bianca' }, { inicio: iso('2026-11-27', '13:30'), profissional: 'Joana' }, { inicio: iso('2026-11-27', '14:00'), profissional: 'Joana' }];
  assert.equal(A.Mensagens.horarios({ paciente: 'Maria', servico: 'Acupuntura (apenas)', profissional: null, vagas: mesmaHora }, hoje),
    'Maria, tenho estes horários de acupuntura: amanhã às 13:30 (Bianca) ou amanhã às 14:00 (Joana). Qual fica melhor?');
  assert.equal(A.Mensagens.horarios({ paciente: 'Maria', servico: 'Acupuntura', profissional: null, vagas: [] }, hoje), null);
  assert.equal(A.Mensagens.desmarcado({ paciente: '', inicio: iso('2026-12-03', '09:30'), profissional: 'Dr. Marcos' }, hoje),
    'Olá! Desmarquei o seu horário de quinta-feira, 03/12 às 09:30 com o Dr. Marcos. Quando quiser remarcar, é só me chamar por aqui.');
  assert.equal(A.quandoPorExtenso(iso('2026-11-29', '08:00'), hoje), 'domingo, 29/11 às 08:00');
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

test('a grade do mês é sempre 6 × 7, de domingo a sábado, como a GradeDoMes do Clinica', () => {
  const nov = A.gradeDoMes('2026-11-01');
  assert.equal(nov.length, 42);
  assert.equal(nov[0], '2026-11-01');            // 1º de novembro/2026 é domingo
  assert.equal(nov[41], '2026-12-12');
  const jan = A.gradeDoMes('2027-01-01');
  assert.equal(jan[0], '2026-12-27');            // a foto 11 dos apps: começa no 27 de dezembro
  assert.equal(jan[5], '2027-01-01');
  assert.equal(A.gradeDoMes('2027-02-01').length, 42); // fevereiro de 4 semanas também ocupa 6 linhas
  for (const mes of A.mesesParaEscolher('2026-11-26')) assert.equal(new Date(A.gradeDoMes(mes)[0] + 'T12:00:00Z').getUTCDay(), 0);
});

test('o seletor oferece o mês atual e os 6 seguintes, com o nome do mês', () => {
  assert.deepEqual(A.mesesParaEscolher('2026-11-26'), ['2026-11-01', '2026-12-01', '2027-01-01', '2027-02-01', '2027-03-01', '2027-04-01', '2027-05-01']);
  assert.equal(A.nomeDoMes('2027-03-01'), 'Março 2027');
  assert.equal(A.fimDoMes('2027-02-01'), '2027-02-28');
  assert.equal(A.tituloDoDia('2026-11-27'), 'sexta-feira, 27/11');
});

test('com "qualquer um", um botão por horário (o primeiro profissional livre nele)', () => {
  const v = [{ inicio: iso('2026-11-27', '14:00'), profissional: 'Dra. Helena' }, { inicio: iso('2026-11-27', '14:00'), profissional: 'Dr. Túlio' },
             { inicio: iso('2026-11-27', '08:30'), profissional: 'Dr. Túlio' }, { inicio: iso('2026-11-28', '09:00'), profissional: 'Dra. Helena' }];
  assert.deepEqual(A.doDia(v, '2026-11-27', true).map(x => x.profissional), ['Dr. Túlio', 'Dra. Helena']);
  assert.equal(A.doDia(v, '2026-11-27', false).length, 3);
});

test('o calendário só deixa tocar o dia com vaga; o de fora do mês e o passado ficam apagados', () => {
  const html = A.htmlCalendario({ mes: '2026-11-01', hoje: '2026-11-26', diasComVaga: new Set(['2026-11-27', '2026-11-20']), dia: '2026-11-27', carregando: false });
  assert.equal((html.match(/class="ag-dia/g) || []).length, 42);
  assert.match(html, /class="ag-dia ag-tem ag-sel" data-ag="dia" data-dia="2026-11-27"/);
  assert.match(html, /class="ag-dia ag-passado" disabled[^>]*><span class="ag-num">20</); // vaga no passado não conta
  assert.match(html, /class="ag-dia ag-fora" disabled[^>]*><span class="ag-num">1</);    // 1º de dezembro, de fora
  assert.match(html, /data-ag="mes" data-k="-1" disabled/);                               // não volta antes do mês atual
  assert.match(html, /data-ag="mes-hoje" disabled>Hoje/);
  assert.match(html, /<option value="2027-05-01" >Maio 2027<\/option>/);
});

test('o botão de horário mostra o nome curto do profissional, inteiro só no title (nada corta)', () => {
  const html = A.htmlSlots({ dia: '2026-11-27', vagas: [{ inicio: iso('2026-11-27', '09:00'), profissional: 'Dra. Helena Duarte Fictícia' }], profissionalFixo: false });
  assert.match(html, /<small>Dra\. Helena<\/small>/);
  assert.match(html, /title="09:00 · Dra\. Helena Duarte Fictícia"/);
});

test('as mensagens da reserva sem ficha são as do Clinica #414 (RascunhosDaConversa), palavra por palavra', () => {
  assert.equal(A.Mensagens.reserva({ nome: 'Fernanda Lopes', servico: 'Acupuntura (apenas)', inicio: iso('2026-11-27', '14:00'), profissional: 'Dra. Helena' }, hoje),
    'Pronto, Fernanda! Reservei acupuntura para amanhã às 14:00 com a Dra. Helena. No dia, chegue 10 minutos antes para fazermos o seu cadastro. Qualquer coisa é só chamar.');
  assert.equal(A.Mensagens.reserva({ nome: 'Fernanda', servico: 'Acupuntura', inicio: iso('2026-11-27', '14:00'), profissional: 'Dra. Helena', convenio: 'Unimed' }, hoje),
    'Pronto, Fernanda! Reservei acupuntura para amanhã às 14:00 com a Dra. Helena. No dia, chegue 10 minutos antes para fazermos o seu cadastro, e traga a carteirinha da Unimed. Qualquer coisa é só chamar.');
  assert.equal(A.Mensagens.reservaRemarcada({ nome: 'Fernanda', servico: 'Acupuntura', antes: iso('2026-11-27', '14:00'), inicio: iso('2026-12-03', '09:30'), profissional: 'Dra. Helena' }, hoje),
    'Pronto, Fernanda! A sua reserva de acupuntura passou de amanhã às 14:00 para quinta-feira, 03/12 às 09:30 com a Dra. Helena. Qualquer coisa é só chamar.');
  assert.equal(A.Mensagens.reservaCancelada({ nome: 'Fernanda', inicio: iso('2026-11-27', '14:00') }, hoje),
    'Fernanda, cancelei a sua reserva de amanhã às 14:00. Quando quiser outro horário, é só me chamar por aqui.');
  assert.equal(A.Mensagens.reservaCancelada({ nome: '', inicio: iso('2026-11-27', '14:00') }, hoje).slice(0, 20), 'Olá! Cancelei a sua ');
});

// Reserva de horário sem ficha (nov/2026, proposta aprovada pelo dono): só o nome e particular/convênio; sem CPF nem
// carteirinha; os 3 motivos e o limite de 2 são os do Clinica (ReservaDeHorario / ReservaDeHorarioRegras).
test('reservar pede só o nome e particular ou convênio, e diz que é reserva, não cadastro', () => {
  const html = A.htmlReservar({ quando: 'sex 27/11 · 14:00', de: null, profissional: 'Dra. Fictícia', oque: 'Acupuntura', nome: 'Fernanda <script>', via: 'Convênio', convenio: 'Amil', aviso: '' });
  assert.match(html, /Reservar o horário/);
  assert.match(html, /value="Fernanda &lt;script&gt;"/);
  assert.match(html, /Qual convênio/); assert.match(html, /<option selected>Amil<\/option>/);
  assert.match(html, /É uma reserva, não um cadastro\./);
  assert.doesNotMatch(html, /CPF|carteirinha da/i);
  const particular = A.htmlReservar({ quando: 'x', de: null, profissional: 'p', oque: 'o', nome: 'n', via: 'Particular', convenio: 'Amil', aviso: '' });
  assert.doesNotMatch(particular, /Qual convênio/);
  const remarcar = A.htmlReservar({ quando: 'seg 30/11 · 09:00', de: 'sex 27/11 14:00', profissional: 'p', oque: 'o', nome: 'n', via: 'Particular', convenio: '', aviso: 'Horário reservado.' });
  assert.match(remarcar, /Remarcar a reserva/); assert.doesNotMatch(remarcar, /data-ag-campo="nome"/); assert.match(remarcar, /A agenda recusou/);
});

test('a reserva tem selo "sem ficha", Remarcar/Desmarcar só para quem assumiu, e avisa no limite de 2', () => {
  const uma = [{ id: 7, quando: 'sex 27/11 · 14:00', linha: 'Acupuntura · Dra. Helena · Particular' }];
  const html = A.htmlReservas({ reservas: uma, podeMexer: true });
  assert.match(html, /ag-reserva/); assert.match(html, /sem ficha/); assert.match(html, /data-ag="remarcar-reserva" data-id="7"/);
  assert.match(html, /Virar paciente: no balcão/); assert.doesNotMatch(html, /reservas abertas/);
  assert.doesNotMatch(A.htmlReservas({ reservas: uma, podeMexer: false }), /data-ag="remarcar-reserva"/);
  assert.equal(A.htmlReservas({ reservas: [], podeMexer: true }), '');
  assert.equal(A.LIMITE_DE_RESERVAS, 2);
  assert.match(A.htmlReservas({ reservas: [...uma, { ...uma[0], id: 8 }], podeMexer: true }), /já tem 2 reservas abertas/);
});

test('desmarcar a reserva oferece exatamente os 3 motivos da clínica', () => {
  assert.deepEqual(A.MOTIVOS_DA_RESERVA, ['A pessoa pediu', 'Não respondeu', 'A clínica precisou']);
  const html = A.htmlDesmarcarReserva({ quando: 'sex 27/11 · 14:00', linha: 'Acupuntura · Dra. Helena', motivo: 'Não respondeu', aviso: '' });
  assert.equal((html.match(/name="agMotivo"/g) || []).length, 3);
  assert.match(html, /value="Não respondeu" checked/);
});

test('a resposta ao lembrete da reserva tem as mesmas palavras da agenda dos apps (ReservasNaAgendaDoDia.Resposta)', () => {
  assert.deepEqual(['confirmed', 'reschedule-requested', 'cancel-requested', 'sent'].map(c => A.respostaDoLembrete(c)[0]),
    ['Confirmou', 'Não vem — remarcar', 'Pediu para cancelar', 'Não confirmou']);
  assert.equal(A.respostaDoLembrete(''), null);
  const cartao = A.htmlReservas({ podeMexer: true, reservas: [{ id: 3, quando: 'sex 27/11 · 14:00', linha: 'Acupuntura', lembrete: 'cancel-requested' }] });
  assert.match(cartao, /sem ficha/); assert.match(cartao, /Pediu para cancelar/);
  assert.doesNotMatch(A.htmlReservas({ podeMexer: true, reservas: [{ id: 3, quando: 'x', linha: 'y', lembrete: '' }] }), /Confirmou|Não confirmou/);
});

test('o rodapé da reserva tem Voltar e o botão principal; desmarcar só com motivo', () => {
  assert.match(A.htmlRodapeReservar({ remarcando: false, enviando: false }), /data-ag="voltar">Voltar<\/button>.*data-ag="reservar" >Reservar</);
  assert.match(A.htmlRodapeReservar({ remarcando: true, enviando: false }), />Remarcar</);
  assert.match(A.htmlRodapeDesmarcarReserva({ motivo: '', enviando: false }), /disabled/);
  assert.doesNotMatch(A.htmlRodapeDesmarcarReserva({ motivo: 'A pessoa pediu', enviando: false }), /disabled/);
});
