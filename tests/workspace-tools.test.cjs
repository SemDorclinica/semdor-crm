const {test} = require('node:test');
const assert = require('node:assert/strict');
const {textMatches,search,dayKey,daySummary,nextUnassigned,clinicPending} = require('../src/Clinica.Crm/wwwroot/workspace-tools.js');

test('busca textual aceita termos em ordem diferente e não ignora palavras ausentes',()=>{
 assert.equal(textMatches('Recepção · Endereço da clínica','  CLINICA endereço '),true);
 assert.equal(textMatches('Endereço da clínica','clinica pagamento'),false);
 assert.equal(textMatches('texto','  '),true);
});
test('telefone formatado usa somente o campo de telefone e preserva termos de texto',()=>{
 const record={kind:'contact',label:'João Silva',detail:'Contato',phone:'5511999990001'};
 assert.equal(search([record],'joao +55 (11) 99999-0001')[0].label,'João Silva');
 assert.equal(search([record],'joao (11) 99999-0002').length,0);
 assert.equal(search([{kind:'task',label:'Tarefa 11999990001'}],'(11) 99999-0001').length,0);
 assert.equal(textMatches('João','joao11','5511999990001'),false);
});

test('busca aceita acentos e termos em nome, etiquetas e número',()=>{
 const rows=[{kind:'contact',id:'a',label:'João Silva',detail:'5527999999999',keywords:'Acupuntura'}];
 assert.equal(search(rows,'joao acupuntura')[0].id,'a');
 assert.equal(search(rows,'279999')[0].id,'a');
 assert.equal(search(rows,'joao financeiro').length,0);
});
test('busca vazia apresenta navegação e não lista pacientes',()=>{
 assert.deepEqual(search([{kind:'contact',label:'Marina'},{kind:'page',label:'Agenda'}],''),[{kind:'page',label:'Agenda'}]);
});
test('busca limita resultados e prioriza título exato',()=>{
 const rows=Array.from({length:40},(_,i)=>({kind:'task',id:i,label:'Agenda '+i}));rows.push({kind:'page',id:'exact',label:'Agenda'});
 const results=search(rows,'agenda');assert.equal(results.length,30);assert.equal(results[0].id,'exact');
});
test('dia da clínica usa Brasília, inclusive na virada UTC',()=>{
 assert.equal(dayKey('2026-09-30T01:00:00Z'),'2026-09-29');assert.equal(dayKey('invalid'),'');
});
test('Meu dia inclui somente tarefas minhas pendentes até hoje',()=>{
 const base={agentId:'a',done:false,dueAt:'2026-09-29T19:00:00Z'};
 const s=daySummary({agentId:'a',now:Date.parse('2026-09-29T18:00:00Z'),tasks:[{...base,id:'today'},{...base,id:'old',dueAt:'2026-09-28T12:00:00Z'},{...base,id:'other',agentId:'b'},{...base,id:'done',done:true},{...base,id:'future',dueAt:'2026-09-30T12:00:00Z'}]});
 assert.deepEqual(s.due.map(t=>t.id),['old','today']);assert.equal(s.overdue,1);
});
test('agenda do dia exclui cancelamentos e respeita o dia local',()=>{
 const s=daySummary({now:Date.parse('2026-09-29T18:00:00Z'),appointments:[{id:1,status:'scheduled',startsAt:'2026-09-30T01:00:00Z'},{id:2,status:'Cancelado',startsAt:'2026-09-29T15:00:00Z'},{id:3,status:'scheduled',startsAt:'2026-09-30T15:00:00Z'}]});
 assert.deepEqual(s.appointments.map(a=>a.id),[1]);
});
test('espera humana não depende de não lidas e exclui encerradas',()=>{
 const s=daySummary({conversations:[{id:'a',unread:0,waitingSince:'2026-09-29T13:00:00Z'},{id:'b',unread:2},{id:'c',closed:true,waitingSince:'2026-09-29T12:00:00Z'}]});assert.deepEqual(s.waiting.map(c=>c.id),['a']);
});
test('próximo da fila respeita número/fila e não toma conversa de outro atendente',()=>{
 const base={queue:'Recepção',sender:'1',lastIncoming:'2026-09-29T13:00:00Z'};
 const rows=[{...base,id:'current'},{...base,id:'owned',agentId:'b'},{...base,id:'closed',closed:true},{...base,id:'otherNumber',sender:'2'},{...base,id:'otherQueue',queue:'Financeiro'},{...base,id:'next'}];
 assert.equal(nextUnassigned(rows,{currentId:'current',queue:'Recepção',sender:'1'}).id,'next');
 assert.equal(nextUnassigned(rows,{queue:'Inexistente'}),null);
});
test('próximo atendimento respeita clínica e especialidade escolhidas pela recepção',()=>{
 const base={queue:'Recepção',sender:'único',lastIncoming:'2026-09-29T13:00:00Z'};
 const rows=[{...base,id:'dor',serviceGroup:'Clínica Sem Dor',receptionTopic:'Tratamento para Dor'},{...base,id:'acupuntura',serviceGroup:'Clínica Sem Dor',receptionTopic:'Acupuntura'},{...base,id:'outra',serviceGroup:'Outras Especialidades',receptionTopic:'Psiquiatria'}];
 assert.equal(nextUnassigned(rows,{serviceGroup:'Clínica Sem Dor',topic:'Acupuntura'}).id,'acupuntura');
 assert.equal(nextUnassigned(rows,{serviceGroup:'Outras Especialidades',topic:'Acupuntura'}),null);
});
test('confirmações pendentes incluem avisados sem resposta e excluem passados, cancelados e respondidos',()=>{
 const base={startsAt:'2026-09-30T12:00:00Z',status:'scheduled',confirmation:'pending'};
 const r=clinicPending([{...base,id:1},{...base,id:2,status:'Cancelado'},{...base,id:3,confirmation:'responded'},{...base,id:4,startsAt:'2026-09-28T12:00:00Z'},{...base,id:5,confirmation:'notified'}],[],Date.parse('2026-09-29T12:00:00Z'));
 assert.deepEqual(r.pending.map(a=>a.id),[1,5]);
});
test('pendências separam remarcações abertas de falhas, sem incluir menus ou recalls',()=>{
 const r=clinicPending([], [{id:'r',kind:'reschedule',state:'attention'},{id:'done',kind:'reschedule',state:'done'},{id:'uncertain',kind:'reminder',state:'uncertain'},{id:'blocked',kind:'decision',state:'blocked'},{id:'menu',kind:'menu',state:'failed'},{id:'recall',kind:'recall',state:'failed'},{id:'delivered',kind:'reminder',state:'delivered'}]);
 assert.deepEqual(r.reschedules.map(j=>j.id),['r']);assert.deepEqual(r.issues.map(j=>j.id),['uncertain','blocked']);
});

 test('próximo da fila aguarda humanos e deixa a IA continuar seus atendimentos', () => {
  const records = [{id:'ai',attendanceMode:'ai',lastIncoming:'2026-09-29T10:00:00Z'}, {id:'human',attendanceMode:'waiting-human',lastIncoming:'2026-09-29T11:00:00Z'}];
  assert.equal(nextUnassigned(records).id, 'human');
});
