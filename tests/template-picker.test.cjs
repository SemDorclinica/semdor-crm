const {test}=require('node:test');
const assert=require('node:assert/strict');
const {merge,valid}=require('../src/Clinica.Crm/wwwroot/template-picker.js');
const library=require('../src/Clinica.Crm/wwwroot/message-library.json');
const draft={name:'semdor_exemplo',title:'Horário solicitado',language:'pt_BR',category:'UTILITY',body:'Olá, {{1}}!',parameters:['Primeiro nome'],examples:['Marina'],buttons:[],purpose:'Horário solicitado pelo paciente.'};
const registered={name:draft.name,language:draft.language,category:'UTILITY',status:'APPROVED',text:draft.body,parameters:1,supported:true,buttons:[]};
test('library drafts are visible but cannot be sent without registration',()=>{
 const rows=merge(library.templates,[],true);
 assert.equal(rows.length,12);assert.ok(rows.every(t=>!t.sendable&&t.status==='Cadastro pendente'));
});
test('failed approval lookup cannot claim missing registration or enable sending',()=>{
 const [t]=merge([draft],[registered],false);
 assert.equal(t.status,'Aprovação não consultada');assert.equal(t.sendable,false);
});
test('provider body and category override drafts; mismatched parameters use neutral labels',()=>{
 const [t]=merge([draft],[{...registered,text:'Referência: {{1}}',category:'MARKETING'}],true);
 assert.equal(t.text,'Referência: {{1}}');assert.equal(t.category,'MARKETING');assert.deepEqual(t.labels,['Informação 1']);assert.deepEqual(t.examples,[]);
});
test('exact name and language match; unrelated provider models stay separate',()=>{
 const rows=merge([draft],[{...registered,language:'en'}],true);
 assert.equal(rows.length,2);assert.equal(rows[0].sendable,false);assert.equal(rows[1].source,'provider');assert.equal(rows[1].sendable,true);
});
test('matching approved draft keeps friendly labels and appears only once',()=>{
 const rows=merge([draft],[registered],true);
 assert.equal(rows.length,1);assert.deepEqual(rows[0].labels,['Primeiro nome']);assert.equal(rows[0].title,draft.title);assert.equal(rows[0].sendable,true);
});
test('pending, rejected, unsupported and interactive templates cannot be sent manually',()=>{
 for(const change of [{status:'PENDING'},{status:'REJECTED'},{supported:false},{buttons:['Confirmar']}])assert.equal(merge([draft],[{...registered,...change}],true)[0].sendable,false);
});
test('appointment reminders remain bound to automation, including the text fallback',()=>{
 for(const d of library.templates.filter(d=>d.automation==='reminder')){
  const [t]=merge([d],[{...registered,name:d.name,text:d.body,parameters:d.parameters.length,buttons:[]}],true);
  assert.equal(t.sendable,false);assert.equal(t.status,'Envio pela agenda');
 }
});
test('send requires all parameters, no whitespace-only, multiline or overlong values',()=>{
 const [t]=merge([draft],[registered],true);
 assert.equal(valid(t,['Marina']),true);
 for(const values of [[],[''],['  '],['a\nb'],['a\rb'],['x'.repeat(501)],['Marina','Extra']])assert.equal(valid(t,values),false);
 assert.equal(valid({...t,sendable:false},['Marina']),false);
 assert.equal(valid({...t,parameters:0},[]),true);
});
