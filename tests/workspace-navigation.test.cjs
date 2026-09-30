const {test} = require('node:test');
const assert = require('node:assert/strict');
const {parse,hash,createQueue} = require('../src/Clinica.Crm/wwwroot/workspace-navigation.js');
const pages={inbox:'Atendimentos',contacts:'Contatos',settings:'Configurações',quick:'Respostas',recall:'Recall'};
const sections={quick:'Respostas',automation:'Atendimento'};

test('links diretos, aliases e fragmentos desconhecidos resultam em telas válidas',()=>{
 assert.equal(parse('#contacts',pages,sections).page,'contacts');
 assert.deepEqual(parse('#quick',pages,sections),{page:'settings',section:'quick',conversationId:null});
 assert.equal(parse('#recall',pages,sections).page,'recall');
 assert.equal(parse('#constructor',pages,sections).page,'inbox');
 assert.equal(parse('#settings/inexistente',pages,sections,'quick').section,'quick');
});
test('identificador codificado tem ida e volta, e entrada inválida não quebra a navegação',()=>{
 const route={page:'inbox',conversationId:'id/ com espaço'};
 assert.equal(parse(hash(route),pages,sections).conversationId,route.conversationId);
 assert.equal(parse('#inbox/%ZZ',pages,sections).conversationId,null);
 assert.equal(hash({page:'settings',section:'quick'}),'#settings/quick');
});
test('mudança durante envio é adiada e apenas o último destino é aplicado',async()=>{
 let ready=false;const applied=[];
 const queue=createQueue({ready:()=>ready,apply:async value=>applied.push(value)});
 queue.request('#contacts');queue.request('#settings/quick');assert.deepEqual(applied,[]);
 ready=true;await queue.flush();assert.deepEqual(applied,['#settings/quick']);
});
test('resposta de conversa antiga não substitui o destino mais recente',async()=>{
 let release;const gate=new Promise(resolve=>release=resolve),shown=[];
 const queue=createQueue({apply:async(value,current)=>{if(value==='old')await gate;if(current())shown.push(value);}});
 const task=queue.request('old');queue.request('new');release();await task;
 assert.deepEqual(shown,['new']);
});
test('eventos duplicados do histórico não repetem a leitura em andamento',async()=>{
 let release;const gate=new Promise(resolve=>release=resolve),read=[];
 const queue=createQueue({apply:async value=>{read.push(value);await gate;}});
 const task=queue.request('#inbox/id');queue.request('#inbox/id');release();await task;
 assert.deepEqual(read,['#inbox/id']);
});
test('sair ou escolher outra tela invalida a leitura e erros antigos',async()=>{
 let release;const gate=new Promise(resolve=>release=resolve),shown=[],errors=[];
 const queue=createQueue({apply:async(value,current)=>{await gate;if(current())shown.push(value);throw Error('old');},error:e=>errors.push(e.message)});
 const task=queue.request('private');queue.cancel();release();await task;
 assert.deepEqual(shown,[]);assert.deepEqual(errors,[]);
});
