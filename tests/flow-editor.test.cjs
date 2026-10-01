'use strict';
const test=require('node:test'),assert=require('node:assert/strict'),fs=require('node:fs'),vm=require('node:vm');
const code=fs.readFileSync(require.resolve('../src/Clinica.Crm/wwwroot/app.js'),'utf8');
const option=(key,extra={})=>({key:String(key),label:'Especialidade '+key,human:true,...extra});

test('serialização inclui opções recolhidas e mantém os destinos e coberturas',()=>{
 const rows=[true,false,true].map((hidden,i)=>({hidden,dataset:{legacyQueue:'Recepção'},querySelector(selector){const values={'[data-flowkey]':String(i+1),'[data-flowlabel]':'Opção '+i,'[data-flowagent]':'ana','[data-flowspecialty]':'Acupuntura','[data-flowsubmenu]':'','[data-flowdescription]':''};return {value:values[selector],checked:selector==='[data-flowhuman]'};},querySelectorAll:()=>[{value:'bia'}]}));
 const context={$:()=>({children:rows})};vm.createContext(context);
 vm.runInContext(code.slice(code.indexOf('function readFlowOptions('),code.indexOf('function updateFlowPreview(')),context);
 const options=context.readFlowOptions();assert.equal(options.length,3);
 assert.deepEqual(Array.from(options,o=>o.key),['1','2','3']);
 for(const o of options){assert.equal(o.agentId,'ana');assert.equal(o.specialtyCode,'Acupuntura');assert.deepEqual(Array.from(o.coverAgentIds),['bia']);}
});
test('nova opção encaminha para atendimento humano e abre seus campos de edição',()=>{
 let click,created,selected=false;
 const context={on:(id,event,handler)=>click=handler,readFlowOptions:()=>[option(1)],toast:()=>assert.fail('Não está no limite'),$:()=>({insertAdjacentHTML(){}}),flowOptionRow:o=>{created=o;return '';},flowDirty:false,clinicFlowChanged(){context.flowDirty=true;},flowEditor:{selectLast(){selected=true;}}};
 vm.createContext(context);const start=code.indexOf("on('addFlowOption'");
 vm.runInContext(code.slice(start,code.indexOf("$('flowSubmenus')",start)),context);click();
 assert.equal(created.key,'2');assert.equal(created.human,true);assert.equal(context.flowDirty,true);assert.equal(selected,true);
});
