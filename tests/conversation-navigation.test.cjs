const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs');
const vm=require('node:vm');
const code=fs.readFileSync('src/Clinica.Crm/wwwroot/app.js','utf8');
const start=code.indexOf('async function open('),end=code.indexOf('\nfunction renderDetail',start);
function harness(api){
 const elements={replyText:{value:'Rascunho antigo'},historySearch:{value:''},messages:{scrollTop:0,scrollHeight:100}};
 const context={api,elements,current:{id:'old'},session:{agentId:'ana'},compose:'reply',filter:'all',drafts:new Map([['new:reply','Rascunho da segunda conversa']]),
  navigation:{cancel:()=>()=>true},$:id=>elements[id],remember(){if(context.current)context.drafts.set(context.current.id+':'+context.compose,elements.replyText.value);},
  document:{querySelectorAll:()=>[]},cancelMediaWork(){},showPage(){},writeRoute(){},renderRows(){},renderDetail(){},markCurrentRead:async()=>{}};
 vm.createContext(context);vm.runInContext(code.slice(start,end),context);return context;
}
test('texto digitado durante a leitura de outra conversa não é perdido nem misturado',async()=>{
 let release;const c=harness(()=>new Promise(resolve=>release=resolve));
 const task=c.open('new');c.elements.replyText.value='Texto completado durante a leitura';release({id:'new',closed:false});await task;
 assert.equal(c.current.id,'new');assert.equal(c.drafts.get('old:reply'),'Texto completado durante a leitura');
 assert.equal(c.elements.replyText.value,'Rascunho da segunda conversa');
});
test('busca antiga não substitui conversa depois de outra escolha ou saída da sessão',async()=>{
 for(const logout of [false,true]){
  let release,current=true;const c=harness(()=>new Promise(resolve=>release=resolve));
  const task=c.open('new',false,()=>current);if(logout)c.session={};else current=false;
  release({id:'new',closed:false});assert.equal(await task,false);
  assert.equal(c.current.id,'old');assert.equal(c.elements.replyText.value,'Rascunho antigo');
 }
});
test('falha de permissão preserva rascunho e não apresenta o paciente solicitado',async()=>{
 const c=harness(async()=>{throw Object.assign(Error('Sem acesso'),{status:403});});
 await assert.rejects(c.open('new'));assert.equal(c.current.id,'old');assert.equal(c.drafts.get('old:reply'),'Rascunho antigo');
});
