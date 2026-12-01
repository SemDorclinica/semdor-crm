const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs');
const vm=require('node:vm');
const WorkspaceTools=require('../src/Clinica.Crm/wwwroot/workspace-tools.js');
const code=fs.readFileSync('src/Clinica.Crm/wwwroot/app.js','utf8');
const selectionStart=code.indexOf('function inboxSelection(');
assert.ok(selectionStart>=0);
const functionCode=code.slice(selectionStart,code.indexOf('function renderRows()'));
const responseCode=code.slice(code.indexOf('function serviceResponseMatches('),code.indexOf('\nfunction ',code.indexOf('function serviceResponseMatches(')));
const filterCode=code.slice(code.indexOf('function renderWorkspaceFilters()'),code.indexOf('\nlet workspaceSearchResults'));
const clickCode=code.split('\n').find(line=>line.startsWith("on('nextWaiting','click'"));
const queueCode=code.split('\n').find(line=>line.startsWith('function renderServiceQueue()'));
const now=Date.now();
const record=(id,other={})=>({id,contact:'5511999990001',name:'João · exemplo',tags:['Recepção'],
 queue:'Recepção',sender:'único',serviceGroup:'Clínica Sem Dor',receptionTopic:'Acupuntura',specialtyCode:'acu',
 priority:'Normal',unread:1,attendanceMode:'waiting-human',lastIncoming:new Date(now-60000).toISOString(),
 updatedAt:new Date(now-60000).toISOString(),...other});
function harness(conversations){
 const elements=Object.fromEntries(['search','queueFilter','inboxFilter','serviceGroupFilter','specialtyFilter','followupFilter','priorityFilter','responseFilter','sortConversations'].map(id=>[id,{value:'',selectedOptions:[{textContent:id}]}]));
 Object.assign(elements,{onlyUnread:{checked:false},activeInboxFilters:{},activeInboxFilterText:{},nextWaiting:{},serviceQueueSummary:{}});
 elements.responseFilter.value='all';elements.sortConversations.value='recent';
 const events={},opened=[],notices=[];
 const context={WorkspaceTools,SituacaoDaConversa:require('../src/Clinica.Crm/wwwroot/situacao-da-conversa.js'),situacao:'attend',conversations,current:null,filter:'all',session:{agentId:'ana'},Date,
  $:id=>elements[id],name:c=>c.name,card:c=>({tags:c.tags}),specialtyName:code=>code==='acu'?'Acupuntura':'Psiquiatria',agent:id=>id==='ana'?'Ana · recepção':'Bia · recepção',
  html:(id,value)=>elements[id].content=value,on:(id,event,handler)=>events[id]=handler,run:fn=>fn(),open:async id=>opened.push(id),toast:value=>notices.push(value)};
 vm.createContext(context);vm.runInContext(functionCode+'\n'+responseCode+'\n'+filterCode+'\n'+clickCode+'\n'+queueCode,context);
 return {context,elements,events,opened,notices};
}
test('fila vazia pela busca desabilita o próximo e nunca abre conversa de fora',async()=>{
 const h=harness([record('a')]);h.elements.search.value='inexistente';h.context.renderWorkspaceFilters();
 assert.equal(h.elements.nextWaiting.disabled,true);await h.events.nextWaiting();assert.deepEqual(h.opened,[]);
});
test('busca encontra nome, responsável e clínica em qualquer ordem, com acentos',()=>{
 const h=harness([record('a',{agentId:'ana'})]);h.elements.search.value='ana dor joao';
 assert.deepEqual(Array.from(h.context.inboxSelection(),c=>c.id),['a']);
 h.elements.search.value='bia joao';assert.equal(h.context.inboxSelection().length,0);
});
test('busca de telefone formatado encontra atendimento sem depender da pontuação',()=>{
 const h=harness([record('a')]);h.elements.search.value='Joao +55 (11) 99999-0001';assert.equal(h.context.inboxSelection()[0].id,'a');
 h.elements.search.value='(11) 99999-0002';assert.equal(h.context.inboxSelection().length,0);
});
for(const [input,value,property,excluded] of [
 ['queueFilter','Recepção','queue','Financeiro'],['inboxFilter','único','sender','outro'],
 ['serviceGroupFilter','Clínica Sem Dor','serviceGroup','Outras Especialidades'],
 ['specialtyFilter','Acupuntura','receptionTopic','Psiquiatria'],['priorityFilter','Normal','priority','Urgente']
])test('próximo da fila respeita '+input,()=>{
 const h=harness([record('outside',{[property]:excluded,lastIncoming:new Date(now-3600000).toISOString()}),record('inside')]);h.elements[input].value=value;
 assert.equal(h.context.nextInboxConversation().id,'inside');
});
test('apenas não lidas exclui o mais antigo que já foi lido',()=>{
 const h=harness([record('read',{unread:0,lastIncoming:new Date(now-3600000).toISOString()}),record('unread')]);h.elements.onlyUnread.checked=true;
 assert.equal(h.context.nextInboxConversation().id,'unread');
});
for(const [mode,eligible,excluded] of [
 ['waiting',{waitingSince:new Date(now-60000).toISOString()},{}],
 ['late',{waitingSince:new Date(now-1800000).toISOString()},{waitingSince:new Date(now-60000).toISOString()}],
 ['failed',{deliveryAttention:true},{deliveryAttention:false}]
])test('próximo respeita necessidade de resposta: '+mode,()=>{
 const h=harness([record('outside',{...excluded,lastIncoming:new Date(now-3600000).toISOString()}),record('inside',eligible)]);h.elements.responseFilter.value=mode;
 assert.equal(h.context.nextInboxConversation().id,'inside');
});
test('Meus não avança para uma conversa aberta sem responsável',()=>{
 const h=harness([record('mine',{agentId:'ana'}),record('closed',{closed:true}),record('waiting')]);
 h.context.filter='mine';assert.equal(h.context.nextInboxConversation(),null);
 h.context.filter='all';assert.equal(h.context.nextInboxConversation().id,'waiting');
});
test('dez/2026: as abas da situação — A atender só as abertas, Resolvidos as resolvidas (que o servidor conclui); a busca acha todas',()=>{
 const h=harness([record('aberta'),record('antiga',{closed:true,name:'Paciente Fictícia Antiga'}),record('resolvida',{closed:true,inboxState:'resolved'})]);
 h.context.filter='all';assert.deepEqual(h.context.inboxSelection().map(c=>c.id),['aberta']);
 h.context.situacao='resolved';assert.deepEqual(h.context.inboxSelection().map(c=>c.id),['resolvida']);
 h.context.situacao='attend';
 h.context.filter='waiting';assert.deepEqual(h.context.inboxSelection().map(c=>c.id),['aberta']);
 h.elements.search.value='Fictícia Antiga';assert.deepEqual(h.context.inboxSelection().map(c=>c.id),['antiga']);
});
test('fila ignora conversa atual, responsável, IA e escolha de menu em andamento',()=>{
 const h=harness([record('current'),record('owned',{agentId:'bia'}),record('ai',{attendanceMode:'ai'}),record('menu',{awaitingMenu:true}),record('next')]);
 h.context.current={id:'current'};assert.equal(h.context.nextInboxConversation().id,'next');
});
test('avançar preserva busca, filtros e ordenação; somente abre a conversa elegível',async()=>{
 const h=harness([record('a')]);h.elements.search.value='joao';h.elements.serviceGroupFilter.value='Clínica Sem Dor';h.elements.sortConversations.value='waiting';
 await h.events.nextWaiting();assert.deepEqual(h.opened,['a']);
 assert.equal(h.elements.search.value,'joao');assert.equal(h.elements.serviceGroupFilter.value,'Clínica Sem Dor');assert.equal(h.elements.sortConversations.value,'waiting');
});
test('contadores de espera usam clínica, assunto e fila selecionados',()=>{
 const waiting={waitingSince:new Date(now-1800000).toISOString()};
 const h=harness([record('inside',waiting),record('outside',{...waiting,serviceGroup:'Outras Especialidades'}),record('otherTopic',{...waiting,receptionTopic:'Psiquiatria'}),record('otherQueue',{...waiting,queue:'Financeiro'})]);
 h.elements.serviceGroupFilter.value='Clínica Sem Dor';h.elements.specialtyFilter.value='Acupuntura';h.elements.queueFilter.value='Recepção';
 h.context.renderServiceQueue();assert.match(h.elements.serviceQueueSummary.content,/<strong>1<\/strong><span>Sem resposta/);
 assert.match(h.elements.serviceQueueSummary.content,/<strong>1<\/strong><span>Acima de 15 min/);
 h.elements.search.value='inexistente';h.context.renderServiceQueue();assert.match(h.elements.serviceQueueSummary.content,/<strong>0<\/strong><span>Sem resposta/);
});
test('botões de espera mantêm contagens na seleção ao alternar necessidade de resposta',()=>{
 const h=harness([record('late',{waitingSince:new Date(now-1800000).toISOString()}),record('new',{waitingSince:new Date(now-60000).toISOString()})]);
 h.elements.responseFilter.value='late';assert.equal(h.context.inboxSelection().length,1);
 h.context.renderServiceQueue();assert.match(h.elements.serviceQueueSummary.content,/<strong>2<\/strong><span>Sem resposta/);
 assert.match(h.elements.serviceQueueSummary.content,/<strong>1<\/strong><span>Acima de 15 min/);
});


test('acompanhamento filtra conversas e retornos vencidos sem retirar filtros de fila',()=>{
 const h=harness([record('waiting',{followupState:'waiting-patient'}),record('future',{followupState:'later',resumeAt:new Date(now+3600000).toISOString()}),record('due',{followupState:'later',resumeAt:new Date(now-3600000).toISOString()}),record('outside',{queue:'Financeiro',followupState:'later',resumeAt:new Date(now-3600000).toISOString()})]);
 h.elements.followupFilter.value='waiting-patient';assert.deepEqual(Array.from(h.context.inboxSelection(),c=>c.id),['waiting']);
 h.elements.followupFilter.value='due';h.elements.queueFilter.value='Recepção';assert.deepEqual(Array.from(h.context.inboxSelection(),c=>c.id),['due']);
});
