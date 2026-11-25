'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const WorkspaceTools=require('../src/Clinica.Crm/wwwroot/workspace-tools.js');
const code=fs.readFileSync(path.join(__dirname,'../src/Clinica.Crm/wwwroot/app.js'),'utf8');
const part=(start,end)=>code.slice(code.indexOf(start),code.indexOf(end,code.indexOf(start)));
const base={cycle:1,startedAt:'2026-09-29T12:00:00Z',closed:false,queue:'Recepção',agentId:'bia',firstIncomingAt:'2026-09-29T12:00:00Z',humanReadyAt:'2026-09-29T12:05:00Z',firstReplyAt:'2026-09-29T12:06:30Z',firstReplyAgentId:'ana',firstReplyStatus:'accepted',receptionResponseSeconds:90,patientResponseSeconds:390};
const conversation=(services=[base])=>({id:'fictional',name:'Pessoa fictícia',contact:'5511999990001',sender:'sender',queue:'Agendamento',agentId:'bia',stage:'Em conversa',priority:'Normal',closed:false,services});
function harness(cs=[conversation()]){
 const elements=Object.fromEntries(['reportFrom','reportTo','reportAgent','reportQueue','reportCount','reportTiming','reportTimingHeader'].map(id=>[id,{value:'',options:[{}]}]));
 const rendered={};const context={WorkspaceTools,specialtyName:code=>code||'',conversations:cs,session:{agents:[{id:'ana',name:'Ana'},{id:'bia',name:'Bia'}],queues:['Recepção','Agendamento'],stages:[]},data:{tasks:[]},Date,Intl,
  $:id=>elements[id],html:(id,value)=>rendered[id]=value,options:()=>{},renderServiceOutcomes:()=>{},renderAdOrigins:()=>{},name:c=>c.name,icon:()=>'',initials:()=>'',statuses:{accepted:'Aceita · entrega pendente'},esc:v=>String(v??'').replace(/[<>]/g,c=>c==='<'?'&lt;':'&gt;')};
 vm.createContext(context);vm.runInContext(part('function responseTime(', '\nfunction renderContacts')+'\n'+part('function reportList(',"['reportFrom'")+'\n'+part('function reportDate(',"on('exportReport'")+'\n'+code.split('\n').find(line=>line.startsWith('function csvCell(')),context);
 return {context,elements,rendered};
}
test('cada reabertura entra como ciclo próprio, com estado e fila daquele ciclo',()=>{
 const rows=WorkspaceTools.serviceRows([conversation([{...base,closed:true,queue:'Recepção'},{...base,cycle:2,closed:false,queue:'Agendamento'}])]);
 assert.equal(rows.length,2);assert.equal(rows[0].closed,true);assert.equal(rows[1].queue,'Agendamento');assert.equal(rows[0].contact,'5511999990001');
});
test('período do relatório respeita Brasília em outro fuso do navegador',()=>{
 const prior=process.env.TZ;process.env.TZ='Pacific/Auckland';
 try{const rows=[{...base,startedAt:'2026-09-30T02:59:59Z'},{...base,cycle:2,startedAt:'2026-09-30T03:00:00Z'}];
  assert.equal(WorkspaceTools.reportSelection(rows,{from:'2026-09-29',to:'2026-09-29'})[0].cycle,1);
  assert.equal(WorkspaceTools.reportSelection(rows,{from:'2026-09-30',to:'2026-09-30'})[0].cycle,2);
 }finally{if(prior===undefined)delete process.env.TZ;else process.env.TZ=prior;}
});
test('datas invertidas e inícios inválidos não produzem volume fictício',()=>{
 assert.deepEqual(WorkspaceTools.reportSelection([base],{from:'2026-10-01',to:'2026-09-29'}),[]);
 assert.deepEqual(WorkspaceTools.reportSelection([{...base,startedAt:'invalid'}]),[]);
});
test('filtro de responsável e fila usa os metadados do ciclo e exclui fila histórica desconhecida',()=>{
 const rows=WorkspaceTools.serviceRows([conversation([{...base,closed:true,queue:null},{...base,cycle:2,queue:'Recepção'}])]);
 assert.equal(WorkspaceTools.reportSelection(rows,{queue:'Recepção',agentId:'bia'}).length,1);
 assert.equal(WorkspaceTools.reportSelection(rows,{agentId:'ana'}).length,0);
});
test('média exige relógio registrado e resposta humana válida, sem converter ausências em zero',()=>{
 const rows=[base,{...base,humanReadyAt:null,receptionResponseSeconds:null},{...base,firstReplyAgentId:'automation'},
  {...base,firstReplyAgentId:null},{...base,receptionResponseSeconds:-1},{...base,firstReplyAt:'2026-09-29T12:04:00Z'}];
 assert.deepEqual(WorkspaceTools.responseSummary(rows),{count:1,seconds:90});
 assert.deepEqual(WorkspaceTools.responseSummary(rows.slice(1)),{count:0,seconds:null});
});
test('transferência não atribui a primeira resposta a quem recebeu a conversa',()=>{
 const h=harness();h.context.renderReports();
 assert.match(h.rendered.reportRows,/<td>Ana<\/td><td>0<\/td><td>0<\/td><td>0<\/td><td>1<\/td><td>1<\/td><td>1,5 min<\/td>/);
 assert.match(h.rendered.reportRows,/<td>Bia<\/td><td>1<\/td><td>1<\/td><td>0<\/td><td>0<\/td><td>0<\/td><td>—<\/td>/);
 assert.match(h.rendered.reportMetrics,/1 respostas com início de espera registrado/);
});
test('responder em menos de um minuto é mostrado em segundos e histórico sem medição fica sem média',()=>{
 const h=harness();assert.equal(h.context.responseTime(25),'25 s');assert.equal(h.context.responseTime(null),'—');
 assert.equal(h.context.firstResponse([{...base,humanReadyAt:null,receptionResponseSeconds:null}]),'—');
});
test('autoria histórica fora do cadastro atual continua visível na tabela',()=>{
 const h=harness([conversation([{...base,firstReplyAgentId:'previous-agent'}])]);h.context.renderReports();assert.match(h.rendered.reportRows,/<td>Atendente anterior<\/td><td>0<\/td><td>0<\/td><td>0<\/td><td>1<\/td>/);
});
test('ciclos sem resposta não viram respostas iniciais da linha sem responsável',()=>{
 const h=harness([conversation([{...base,agentId:null,firstReplyAgentId:null,firstReplyAt:null,humanReadyAt:null,receptionResponseSeconds:null}])]);h.context.renderReports();
 assert.match(h.rendered.reportRows,/<td>Sem responsável<\/td><td>1<\/td><td>1<\/td><td>0<\/td><td>0<\/td><td>0<\/td><td>—<\/td>/);
});
test('CSV usa a mesma seleção e registra ciclo, remetente, autoria, entrega e ambos os tempos',()=>{
 const h=harness();h.elements.reportQueue.value='Recepção';const rows=h.context.reportCsvRows();
 assert.equal(rows.length,2);assert.equal(rows[0].length,18);assert.equal(rows[1].length,18);
 assert.equal(rows[1][3],1);assert.ok(!rows[0].some(title=>title.includes('Fila')));assert.equal(rows[1][4],'Bia');assert.equal(rows[1][13],'Ana');
 assert.equal(rows[1][14],'Aceita · entrega pendente');assert.equal(rows[1][15],90);assert.equal(rows[1][16],390);
 h.elements.reportQueue.value='Agendamento';assert.equal(h.context.reportCsvRows().length,1);
});
test('CSV mantém proteção contra fórmulas nos nomes e datas usam Brasília',()=>{
 const h=harness([{...conversation(),name:'=HYPERLINK("fake")'}]);const rows=h.context.reportCsvRows();
 assert.ok(h.context.csvCell(rows[1][0]).includes("'=HYPERLINK"));assert.match(h.context.reportDate('2026-09-30T02:59:00Z'),/29\/09\/2026.*23:59/);
});
test('painel usa o primeiro início de espera pendente em vez da última entrada',()=>{
 const now=Date.now(),c={...conversation(),agentId:null,waitingSince:new Date(now-20*60000).toISOString(),lastIncoming:new Date(now-60000).toISOString(),awaitingMenu:false};
 const h=harness([c,{...c,id:'menu',awaitingMenu:true,waitingSince:null},{...c,id:'ai',attendanceMode:'ai',waitingSince:null}]);h.context.renderDashboard();
 assert.match(h.rendered.attention,/1 atendimento\(s\) aguardando resposta humana.*Maior espera: 20 min/);
 // out/2026: o painel virou os blocos da visão geral; a conversa sem responsável conta como atendimento do período.
 assert.ok(h.rendered.dashBento.includes("Conversas atendidas"));assert.ok(h.rendered.dashBento.includes('Atendimentos por dia'));
});

test('média em expediente distingue zero medido de calendário desconhecido e exige amostra válida',()=>{
 const rows=[{...base,businessResponseSeconds:0},{...base,businessResponseSeconds:30},
  {...base,businessResponseSeconds:null},{...base,businessResponseSeconds:91},
  {...base,humanReadyAt:null,businessResponseSeconds:0},{...base,firstReplyAgentId:'automation',businessResponseSeconds:0}];
 assert.deepEqual(WorkspaceTools.responseSummary(rows,'business'),{count:2,seconds:15});
 assert.deepEqual(WorkspaceTools.responseSummary(rows.slice(2),'business'),{count:0,seconds:null});
});

test('seleção de medição muda média e legenda, preservando responsável, autoria e volume',()=>{
 const h=harness([conversation([{...base,businessResponseSeconds:30}])]);h.elements.reportTiming.value='business';
 h.context.renderReports();assert.match(h.rendered.reportMetrics,/30 s/);assert.match(h.rendered.reportMetrics,/1 respostas com histórico de expediente completo/);
 assert.equal(h.elements.reportTimingHeader.textContent,'Tempo médio em expediente');
 assert.match(h.rendered.reportRows,/<td>Ana<\/td><td>0<\/td><td>0<\/td><td>0<\/td><td>1<\/td><td>1<\/td><td>30 s<\/td>/);
 assert.match(h.rendered.reportRows,/<td>Bia<\/td><td>1<\/td><td>1<\/td><td>0<\/td><td>0<\/td><td>0<\/td><td>—<\/td>/);
 h.elements.reportTiming.value='elapsed';h.context.renderReports();assert.match(h.rendered.reportMetrics,/1,5 min/);
 assert.equal(h.elements.reportTimingHeader.textContent,'Tempo médio corrido');
});

test('CSV mantém tempo total e corrido e acrescenta expediente sem apagar zero ou fabricar nulos',()=>{
 const h=harness([conversation([{...base,businessResponseSeconds:0},{...base,cycle:2,businessResponseSeconds:null}])]);
 h.elements.reportTiming.value='business';const rows=h.context.reportCsvRows();
 assert.equal(rows[0][17],'Tempo em expediente da recepção (s)');assert.equal(rows[1][15],90);assert.equal(rows[1][16],390);
 assert.equal(rows[1][17],0);assert.equal(rows[2][17],'');
});

test('amostra por atendente distingue todas as respostas das que entram na média escolhida',()=>{
 const h=harness([conversation([{...base,businessResponseSeconds:30},{...base,cycle:2,businessResponseSeconds:null},
  {...base,cycle:3,humanReadyAt:null,receptionResponseSeconds:null,businessResponseSeconds:null}])]);
 h.elements.reportTiming.value='business';h.context.renderReports();
 assert.match(h.rendered.reportRows,/<td>Ana<\/td><td>0<\/td><td>0<\/td><td>0<\/td><td>3<\/td><td>1<\/td><td>30 s<\/td>/);
 h.elements.reportTiming.value='elapsed';h.context.renderReports();
 assert.match(h.rendered.reportRows,/<td>Ana<\/td><td>0<\/td><td>0<\/td><td>0<\/td><td>3<\/td><td>2<\/td><td>1,5 min<\/td>/);
});
