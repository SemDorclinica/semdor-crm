'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),vm=require('node:vm'),fs=require('node:fs');
const source=fs.readFileSync('src/Clinica.Crm/wwwroot/app.js','utf8');
function harness(){
 const elements={};const el=id=>elements[id]??={disabled:false,hidden:false,markup:'',reset(){}};
 const ctx={$:el,html:(id,text)=>el(id).markup=text,esc:v=>String(v).replaceAll('<','&lt;').replaceAll('>','&gt;'),date:String};
 vm.createContext(ctx);
 for(const start of ['let aiData=','function clearAi(){','function applyAiSimulation(','function renderAiSimulation(){']){
  const line=source.split(/\r?\n/).find(l=>l.startsWith(start));assert.ok(line,start);vm.runInContext(line,ctx);
 }
 return {ctx,el};
}
test('restored memory is escaped and logout clears it from both state and screen',()=>{
 const h=harness();h.ctx.applyAiSimulation({version:4,handoff:false,history:[],memory:[{topic:'Preferência',statement:'<img src=x onerror=alert(1)>',at:'today'}]});
 assert.match(h.el('aiSimulationMemory').markup,/&lt;img/);assert.doesNotMatch(h.el('aiSimulationMemory').markup,/<img/);
 h.ctx.clearAi();assert.equal(h.el('aiSimulationMemory').markup,'');assert.equal(vm.runInContext('aiSimulationMemory.length',h.ctx),0);
 assert.equal(vm.runInContext('aiSimulationVersion',h.ctx),null);
});
test('restored handoff remains stopped and a new simulation releases the composer',()=>{
 const h=harness();h.ctx.applyAiSimulation({version:5,handoff:true,history:[],memory:[]});assert.equal(h.el('aiRunTest').disabled,true);
 h.ctx.applyAiSimulation({version:6,handoff:false,history:[],memory:[]});assert.equal(h.el('aiRunTest').disabled,false);
 vm.runInContext('aiSimulationBusy=true;renderAiSimulation()',h.ctx);assert.equal(h.el('aiResetSimulation').disabled,true);
});
