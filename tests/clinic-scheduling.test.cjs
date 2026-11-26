'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),vm=require('node:vm'),fs=require('node:fs');
const source=fs.readFileSync('src/Clinica.Crm/wwwroot/app.js','utf8');
const block=source.slice(source.indexOf('// Human-operated workflow;'),source.indexOf('// A agenda dentro da conversa (26/11/2026)'));
function harness(api){
 const events={},forms={},elements={};
 const el=id=>elements[id]??=( {value:'',hidden:false,open:false,textContent:'',checked:true,focus(){},showModal(){this.open=true;},close(){this.open=false;events[id+':close']?.();},addEventListener(type,fn){events[id+':'+type]=fn;}} );
 let pending;
 const ctx={document:{body:{insertAdjacentHTML(){}},addEventListener(){}},current:{id:'conversation-a',agentId:'ana',closed:false},
  api,own:c=>c.agentId==='ana',$:el,submit:(id,fn)=>forms[id]=fn,run:fn=>pending=fn(),html:(id,text)=>el(id).markup=text,
  toast(){},esc:String,clinicTime:String,options:(id,items)=>{el(id).items=items;},remember(){},renderDetail(){},refresh:async()=>{},compose:'reply'};
 vm.createContext(ctx);vm.runInContext(block,ctx);
 vm.runInContext("schedulingContext={conversationId:'conversation-a',appointment:{id:1,patientId:2},items:[]}",ctx);
 return {ctx,el,events,forms,pending:()=>pending};
}
test('a slot response arriving after conversation change cannot populate the new view',async()=>{
 let release;const response=new Promise(r=>release=r);
 const h=harness(async path=>path.endsWith('/slots')?response:{version:1});h.el('schedulingFrom').value='2026-10-10T09:00';
 const work=h.forms.schedulingSearch();await new Promise(r=>setImmediate(r));h.ctx.current={id:'conversation-b',agentId:'ana'};
 release({id:'offer',criterion:'stale',slots:['2026-10-10T09:00:00-03:00']});await work;
 assert.equal(h.el('schedulingCriterion').textContent,'');
});
test('draft typed while checking the clinic is preserved',async()=>{
 let release;const response=new Promise(r=>release=r);const h=harness(async()=>response);
 vm.runInContext("schedulingContext.items=[{id:'offer',result:{startsAt:'2026-10-10T09:00:00-03:00'}}]",h.ctx);
 h.events['schedulingHistory:click']({target:{closest:()=>({dataset:{schedulingDraft:'offer'}})}});
 h.el('replyText').value='Rascunho da recepção';release({text:'Mensagem da clínica'});await h.pending();
 assert.equal(h.el('replyText').value,'Rascunho da recepção');
});
test('an existing draft is preserved without requesting a replacement',()=>{
 let calls=0;const h=harness(async()=>{calls++;});h.el('replyText').value='Preservar';
 vm.runInContext("schedulingContext.items=[{id:'offer',result:{}}]",h.ctx);
 h.events['schedulingHistory:click']({target:{closest:()=>({dataset:{schedulingDraft:'offer'}})}});
 assert.equal(calls,0);assert.equal(h.el('replyText').value,'Preservar');
});
test('disabled integration presents an explanation and hides slot search',async()=>{
 const h=harness(async()=>({enabled:false,items:[]}));await h.ctx.schedulingHistory();
 assert.equal(h.el('schedulingSearch').hidden,true);assert.match(h.el('schedulingStatus').textContent,/não habilitada/);
});
