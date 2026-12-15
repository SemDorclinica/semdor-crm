'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const ReceptionPresence=require('../src/Clinica.Crm/wwwroot/reception-presence.js');
const WorkspaceTools=require('../src/Clinica.Crm/wwwroot/workspace-tools.js');
const code=fs.readFileSync(path.join(__dirname,'../src/Clinica.Crm/wwwroot/app.js'),'utf8');
const part=(start,end)=>code.slice(code.indexOf(start),code.indexOf(end,code.indexOf(start)));
const esc=v=>String(v??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
function harness(){
 const elements={},events={},submits={},rendered={},calls=[],choices={};
 const element=id=>elements[id]??=(id==='transferDialog'?{showModal(){this.open=true;},close(){this.open=false;}}:{value:'',hidden:false,textContent:''});
 const context={crypto:require('node:crypto').webcrypto,WorkspaceTools,specialtyName:code=>code||'',ReceptionPresence,presence:{connected:()=>true},session:{agentId:'ana',queues:['Recepção','Financeiro']},current:{id:'first',version:7,agentId:'bia',queue:'Recepção',name:'Pessoa fictícia',closed:false},data:{team:[{id:'ana',available:true,queues:['Recepção']},{id:'bia',available:true,queues:['Recepção']},{id:'clara',available:false,queues:['Recepção','Financeiro']},{id:'dora',available:true,queues:['Financeiro']}],teamCapacity:[{id:'ana',reached:true}],teamConnections:[{id:'bia',connected:false},{id:'clara',connected:true},{id:'dora',connected:false}]},$:element,on:(id,event,handler)=>events[id+':'+event]=handler,submit:(id,handler)=>submits[id]=handler,canManage:()=>true,own:c=>!c.closed&&c.agentId===context.session.agentId,agent:id=>id??'Fila',name:c=>c.name,options:(id,values,empty)=>{choices[id]={values:JSON.parse(JSON.stringify(values)),empty};element(id).value='';},api:async(path,body)=>{calls.push({path,body});if(context.failure)throw Error(context.failure);return{id:'first',version:8,agentId:null};},refresh:async()=>{},toast:()=>{},html:(id,value)=>rendered[id]=value,esc};
 vm.createContext(context);vm.runInContext(part('let transferContextId=',"\nsubmit('replyForm'"),context);
 vm.runInContext(part('function renderHandoffs(', 'function renderOperationalHealth('),context);
 return {context,elements,events,submits,rendered,calls,choices};
}
test('gestão prepara recuperação com responsável e versão originais e contexto opcional',async()=>{
 const h=harness();h.events['transfer:click']();
 assert.equal(h.elements.transferDialogTitle.textContent,'Reorganizar atendimento');assert.equal(h.elements.transferContext.required,false);assert.equal(h.elements.transferContext.minLength,0);
 assert.match(h.elements.transferSource.textContent,/Responsável atual: bia/);assert.ok(!h.choices.targetAgent.values.some(v=>v[0]==='bia'));assert.ok(h.choices.targetAgent.values.some(v=>v[0]==='ana'));
 h.elements.targetQueue.value='Recepção';h.elements.transferContext.value='Contexto fictício para continuar.';
 h.context.current={id:'second',version:100,agentId:'clara'};await h.submits.transferForm();
 assert.equal(h.calls[0].path,'conversations/first/transfer-requests');assert.equal(h.calls[0].body.version,7);assert.equal(h.context.current.id,'second');assert.equal(h.elements.transferDialog.open,false);
});
test('responsável solicita transferência com aceite e uma atendente não reorganiza conversa de colega',async()=>{
 const h=harness();h.context.current.agentId='ana';h.events['transfer:click']();assert.equal(h.elements.transferContext.required,false);
 h.elements.targetQueue.value='Recepção';await h.submits.transferForm();assert.equal(h.calls[0].path,'conversations/first/transfer-requests');
 const forbidden=harness();forbidden.context.canManage=()=>false;forbidden.events['transfer:click']();assert.equal(forbidden.elements.transferDialog,undefined);assert.equal(forbidden.calls.length,0);
});
test('escolha da próxima atendente distingue pausa, desconexão e capacidade sem prometer atribuição automática',()=>{
 const h=harness();h.events['transfer:click']();
 assert.ok(h.choices.targetAgent.values.some(v=>v[1]==='ana · Limite atingido'));assert.ok(h.choices.targetAgent.values.some(v=>v[1]==='clara · Pausado'));
 h.elements.targetQueue.value='Financeiro';h.events['targetQueue:change']();assert.ok(h.choices.targetAgent.values.some(v=>v[1]==='dora · Desconectado'));assert.equal(h.choices.targetAgent.values.length,2);
 h.elements.targetAgent.value='dora';h.events['targetAgent:change']();assert.match(h.elements.transferAvailability.textContent,/Desconectado.*escolha é manual/);
});
test('conflito não troca silenciosamente a versão nem apaga o contexto da passagem',async()=>{
 const h=harness();h.events['transfer:click']();h.elements.targetQueue.value='Recepção';h.elements.transferContext.value='Próximo passo fictício.';h.context.failure='A conversa mudou. Atualize e tente novamente.';
 await h.submits.transferForm();assert.equal(h.elements.transferDialog.open,true);assert.equal(h.elements.transferContext.value,'Próximo passo fictício.');assert.equal(h.elements.transferError.hidden,false);assert.match(h.elements.transferError.textContent,/conversa mudou/);
 await h.submits.transferForm();assert.equal(h.calls[1].body.version,7);assert.equal(h.calls[1].body.id,h.calls[0].body.id);
});
test('painel da gestão apresenta total e origem, escapa conteúdo e informa limite da lista',()=>{
 const h=harness();h.context.renderHandoffs({total:103,limit:100,conversations:[{id:'a"',name:'<script>fictício</script>',queue:'Recepção',agentId:'bia'}]});
 assert.equal(h.elements.handoffsCount.textContent,'103');assert.match(h.elements.handoffsLimit.textContent,/1 de 103/);assert.doesNotMatch(h.rendered.handoffConversations,/<script>/);assert.match(h.rendered.handoffConversations,/&lt;script&gt;/);assert.match(h.rendered.handoffConversations,/data-open="a&amp;quot;"|data-open="a&quot;"/);assert.match(h.rendered.handoffConversations,/Sem conexão recente/);
});
test('sem pendências, o painel não oferece transferências nem afirma presença física',()=>{
 const h=harness();h.context.renderHandoffs({total:0,limit:100,conversations:[]});assert.equal(h.elements.handoffsCount.textContent,'0');assert.equal(h.elements.handoffsLimit.textContent,'');assert.match(h.rendered.handoffConversations,/nesta checagem/);assert.doesNotMatch(h.rendered.handoffConversations,/data-open/);
});
test('transferir para um setor manda o setor sem responsável, sem pedir aceite nem escolher a equipe dele',async()=>{
 const h=harness();h.context.clinicData={sectors:[{label:'Clínica Mater Yang',group:'Mater Yang',description:'Infertilidade',queue:'Recepção'}]};
 h.context.current.agentId='ana';h.events['transfer:click']();assert.equal(h.elements.targetSectorField.hidden,false);
 assert.deepEqual(h.choices.targetSector.values,[['Clínica Mater Yang','Clínica Mater Yang · Infertilidade']]);
 h.elements.targetSector.value='Clínica Mater Yang';h.events['targetSector:change']();
 assert.deepEqual(h.choices.targetAgent.values.map(v=>v[0]),['bia','clara']);assert.ok(h.choices.targetAgent.values.every(v=>!v[1].startsWith('★')));
 assert.equal(h.choices.targetAgent.empty,'Clínica Mater Yang (sem responsável)');
 assert.match(h.elements.transferAvailability.textContent,/vai para Clínica Mater Yang, sem responsável: aparece no filtro da opção/);assert.doesNotMatch(h.elements.transferAvailability.textContent,/Vai agora para/);
 await h.submits.transferForm();assert.equal(h.calls[0].body.sector,'Clínica Mater Yang');assert.equal(h.calls[0].body.agentId,null);
});
test('sem setores configurados, o campo Setor some e a transferência segue como antes',async()=>{
 const h=harness();h.context.current.agentId='ana';h.events['transfer:click']();assert.equal(h.elements.targetSectorField.hidden,true);
 await h.submits.transferForm();assert.equal(h.calls[0].body.sector,null);
});
