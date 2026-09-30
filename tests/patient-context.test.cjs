'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),vm=require('node:vm'),fs=require('node:fs');
const source=fs.readFileSync('src/Clinica.Crm/wwwroot/app.js','utf8');
const block=source.slice(source.indexOf('let patientContextData='),source.indexOf("$('patientContextBody').addEventListener('click'"));
function harness(api=async()=>view(10)){
 const events={},elements={patientContextDialog:{open:false,showModal(){this.open=true;},addEventListener(type,fn){events[type]=fn;}},
  patientContextName:{},patientContextBody:{addEventListener(type,fn){events[type]=fn;}}};
 const context={api,current:{id:'fixture-conversation',name:'Contato fictício'},name:c=>c.name,$:id=>elements[id],
  html:(id,value)=>elements[id].markup=value,on:(id,type,fn)=>events[id]=fn,
  esc:value=>String(value??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c])),
  clinicTime:v=>v,date:v=>v,recallLabel:v=>v,agent:v=>v,flowState:v=>v};
 vm.createContext(context);vm.runInContext(block,context);
 return {context,elements,events,render(data){context.fixture=data;vm.runInContext('patientContextData=fixture;renderPatientContext()',context);}};
}
function view(patient=null){return {conversationId:'fixture-conversation',configured:true,agendaSync:'2026-09-30',recallSync:'2026-09-30',
 agendaStale:false,recallStale:false,sharedPhone:true,remindersEnabled:false,recallEnabled:false,
 patients:[{id:10,name:'Pessoa <A>'},{id:20,name:'Pessoa B'}],appointments:patient?[{id:patient,patientId:patient,name:'Pessoa '+patient,
  startsAt:'2026-10-01',specialtyName:'Acupuntura',professional:'Equipe',status:'scheduled',confirmation:'pending'}]:[],
 recalls:[],activity:[],tasks:[],selectedPatientId:patient,selectionRequired:patient===null};}

test('telefone compartilhado pede seleção sem oferecer acompanhamento de registro misturado',()=>{
 const h=harness();h.render(view());const body=h.elements.patientContextBody.markup;
 assert.match(body,/Confirme com quem está falando/);assert.match(body,/Selecione o paciente para consultar suas consultas/);
 assert.match(body,/Paciente nesta consulta/);assert.match(body,/Pessoa &lt;A&gt;/);
 assert.doesNotMatch(body,/data-context-task="appointment"|data-context-task="recall"/);
});
test('seleção consulta a API e atualização preserva o paciente escolhido',async()=>{
 const paths=[],h=harness(async path=>{paths.push(path);return view(20);});
 await h.context.openPatientContext(20);await h.events.refreshPatientContext();
 assert.deepEqual(paths,Array(2).fill('conversations/fixture-conversation/clinic-context?patientId=20'));
 assert.match(h.elements.patientContextBody.markup,/<option value="20" selected>/);
 assert.match(h.elements.patientContextBody.markup,/Pessoa 20/);assert.doesNotMatch(h.elements.patientContextBody.markup,/Pessoa 10/);
});
test('resposta atrasada da seleção anterior não troca o paciente atual',async()=>{
 const pending=[],h=harness(()=>new Promise(resolve=>pending.push(resolve)));
 const a=h.context.openPatientContext(10),b=h.context.openPatientContext(20);
 pending[1](view(20));await b;pending[0](view(10));await a;
 assert.match(h.elements.patientContextBody.markup,/Pessoa 20/);assert.doesNotMatch(h.elements.patientContextBody.markup,/Pessoa 10/);
});
test('fechar o painel descarta a seleção e ignora leitura ainda em andamento',async()=>{
 let resolve;const h=harness(()=>new Promise(r=>resolve=r));const request=h.context.openPatientContext(10);
 h.elements.patientContextDialog.open=false;h.events.close();resolve(view(10));await request;
 assert.equal(h.elements.patientContextBody.markup,'');
 assert.equal(vm.runInContext('patientContextData',h.context),null);
});
test('perda de acesso ou mudança do telefone na origem limpa os registros antigos',async()=>{
 const h=harness(async()=>{throw Error('Paciente não encontrado entre os registros deste telefone. Atualize o contexto.');});
 h.render(view(20));await h.context.openPatientContext(20);
 assert.match(h.elements.patientContextBody.markup,/role="alert"/);
 assert.doesNotMatch(h.elements.patientContextBody.markup,/Pessoa 20|data-context-task/);
 assert.equal(vm.runInContext('patientContextData',h.context),null);
});
