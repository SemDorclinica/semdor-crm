const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs');
const vm=require('node:vm');
const code=fs.readFileSync('src/Clinica.Crm/wwwroot/app.js','utf8');
const start=code.indexOf('async function sendConversation('),end=code.indexOf('\nlet templateSelected',start);
function harness(api,refresh){
 const elements={replyText:{value:'Mensagem preparada'},messages:{scrollTop:0,scrollHeight:100}};
 const current={id:'conversation',version:1};const notices=[];
 const context={api,refresh,pending:new Map(),drafts:new Map([['conversation:reply','Mensagem preparada']]),richDrafts:new Map(),current,compose:'reply',crypto:require('node:crypto').webcrypto,$:id=>elements[id],toast:text=>notices.push(text)};
 vm.createContext(context);vm.runInContext(code.slice(start,end),context);return {context,elements,notices};
}
test('network failure preserves draft and request ID for an identical retry',async()=>{
 const h=harness(async()=>{throw Error('Failed to fetch')},async()=>{}),c=h.context;
 await assert.rejects(c.sendConversation(c.current,'reply','Mensagem preparada'));
 const id=c.pending.get('conversation:reply').id;
 assert.equal(c.drafts.get('conversation:reply'),'Mensagem preparada');assert.equal(h.elements.replyText.value,'Mensagem preparada');
 await assert.rejects(c.sendConversation(c.current,'reply','Mensagem preparada'));
 assert.equal(c.pending.get('conversation:reply').id,id);
 await assert.rejects(c.sendConversation(c.current,'reply','Mensagem diferente'));
});
test('accepted send with failed refresh is not presented as a failed submission',async()=>{
 const h=harness(async()=>({id:'conversation',version:2}),async()=>{throw Error('Refresh unavailable')});
 await h.context.sendConversation(h.context.current,'reply','Mensagem preparada');
 assert.equal(h.context.pending.size,0);assert.equal(h.context.drafts.size,0);assert.equal(h.elements.replyText.value,'');
 assert.ok(h.notices.some(t=>t.includes('Envio registrado')));
});
