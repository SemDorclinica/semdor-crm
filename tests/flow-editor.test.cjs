'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const {diagram}=require('../src/Clinica.Crm/wwwroot/flow-editor.js');
const code=fs.readFileSync(require.resolve('../src/Clinica.Crm/wwwroot/app.js'),'utf8');
const option=(key,extra={})=>({key:String(key),label:'Especialidade '+key,human:true,...extra});

test('texto da opção e nome da especialidade mudam de forma independente, preservando o destino',()=>{
 const config={options:[option(1,{label:'Agendar consulta',specialtyCode:'Acupuntura',agentId:'ana',coverAgentIds:['bia']})]};
 const first=diagram(config,[{id:'ana',name:'Ana'}],[{code:'Acupuntura',name:'Acupuntura'}]).nodes.find(n=>n.type==='route');
 config.options[0].label='Quero fazer acupuntura';
 const edited=diagram(config,[{id:'ana',name:'Ana'}],[{code:'Acupuntura',name:'Acupuntura clínica'}]).nodes.find(n=>n.type==='route');
 assert.equal(first.title,'Agendar consulta');assert.equal(edited.title,'Quero fazer acupuntura');
 assert.equal(edited.specialtyName,'Acupuntura clínica');assert.equal(edited.text,'Ana');assert.equal(edited.detail,'1 pessoa de cobertura');assert.equal(edited.id,first.id);
 assert.equal(config.options[0].specialtyCode,'Acupuntura');
});

test('nove especialidades mantêm destinos separados e todas as conexões resolvem um nó',()=>{
 const config={greeting:'Bem-vindo',options:Array.from({length:9},(_,i)=>option(i+1))};
 const before=JSON.stringify(config),map=diagram(config);
 assert.equal(map.nodes.filter(n=>n.type==='route').length,9);
 assert.equal(new Set(map.nodes.map(n=>n.id)).size,map.nodes.length);
 for(const edge of map.edges){assert.ok(map.nodes.some(n=>n.id===edge.from));assert.ok(map.nodes.some(n=>n.id===edge.to));}
 for(const n of map.nodes){assert.ok(n.x+n.w<=map.width);assert.ok(n.y+n.h<=map.height);}
 assert.equal(JSON.stringify(config),before);
});
test('resumo de cobertura exclui a responsável principal e não repete nomes cadastrados',()=>{
 const map=diagram({options:[option(1,{agentId:'ana',coverAgentIds:['ana','bia','bia']})]},[{id:'ana',name:'Ana'}]);
 const route=map.nodes.find(n=>n.type==='route');
 assert.equal(route.text,'Ana');assert.equal(route.detail,'1 pessoa de cobertura');assert.equal(route.warning,false);
});
test('ausência de responsáveis ou de cobertura permanece visível como configuração pendente',()=>{
 for(const extra of [{},{agentId:'ana',coverAgentIds:['ana']},{coverAgentIds:['ana']}]){
  assert.equal(diagram({options:[option(1,extra)]}).nodes.find(n=>n.type==='route').warning,true);
 }
 assert.equal(diagram({options:[option(1,{coverAgentIds:['ana','bia']})]}).nodes.find(n=>n.type==='route').warning,false);
});
test('menus antigos continuam conectados à etapa correta, mesmo quando repetem o número da opção',()=>{
 const map=diagram({options:[option(1,{submenuId:'dor',human:false})],submenus:[{id:'dor',title:'Dor',greeting:'Escolha',options:[option(1)]}]});
 assert.ok(map.edges.some(e=>e.from==='route:root:0'&&e.to==='greeting:dor'&&e.branch));
 assert.ok(map.nodes.some(n=>n.id==='route:dor:0'));
 assert.equal(new Set(map.nodes.map(n=>n.id)).size,map.nodes.length);
});
test('serialização inclui opções ocultas pelo painel e mantém os destinos e coberturas',()=>{
 const rows=[true,false,true].map((hidden,i)=>({hidden,dataset:{legacyQueue:'Recepção'},querySelector(selector){const values={'[data-flowkey]':String(i+1),'[data-flowlabel]':'Opção '+i,'[data-flowagent]':'ana','[data-flowspecialty]':'Acupuntura','[data-flowsubmenu]':'','[data-flowdescription]':''};return {value:values[selector],checked:selector==='[data-flowhuman]'};},querySelectorAll:()=>[{value:'bia'}]}));
 const context={$:()=>({children:rows})};vm.createContext(context);
 vm.runInContext(code.slice(code.indexOf('function readFlowOptions('),code.indexOf('function updateFlowPreview(')),context);
 const options=context.readFlowOptions();assert.equal(options.length,3);
 assert.deepEqual(Array.from(options,o=>o.key),['1','2','3']);
 for(const o of options){assert.equal(o.agentId,'ana');assert.equal(o.specialtyCode,'Acupuntura');assert.deepEqual(Array.from(o.coverAgentIds),['bia']);}
});
test('nova opção encaminha para atendimento humano e abre seu próprio painel de edição',()=>{
 let click,created,selected=false;
 const context={on:(id,event,handler)=>click=handler,readFlowOptions:()=>[option(1)],toast:()=>assert.fail('Não está no limite'),$:()=>({insertAdjacentHTML(){}}),flowOptionRow:o=>{created=o;return '';},flowDirty:false,clinicFlowChanged(){context.flowDirty=true;},flowEditor:{selectLast(){selected=true;}}};
 vm.createContext(context);const start=code.indexOf("on('addFlowOption'");
 vm.runInContext(code.slice(start,code.indexOf("$('flowSubmenus')",start)),context);click();
 assert.equal(created.key,'2');assert.equal(created.human,true);assert.equal(context.flowDirty,true);assert.equal(selected,true);
});
