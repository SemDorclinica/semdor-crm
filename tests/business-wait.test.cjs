'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),vm=require('node:vm'),fs=require('node:fs');
const source=fs.readFileSync('src/Clinica.Crm/wwwroot/app.js','utf8');
const lines=['function responseTime(','function serviceResponseMatches('].map(start=>source.split('\n').find(line=>line.startsWith(start))).join('\n');
function harness(){const elements={responseFilter:{value:'late-business'}};const context={Date,Number,Math,data:{outcomes:{}},$:id=>elements[id],esc:v=>String(v??'')};vm.createContext(context);vm.runInContext(lines,context);return {context,elements};}
const waiting=seconds=>({waitingSince:new Date(Date.now()-8*3600000).toISOString(),waitingBusinessSeconds:seconds});
test('filtro em expediente usa a medição do servidor e exclui períodos sem calendário',()=>{
 const h=harness();assert.equal(h.context.serviceResponseMatches(waiting(900)),true);
 for(const value of [0,899,null,undefined,'900',NaN])assert.equal(h.context.serviceResponseMatches(waiting(value)),false);
 assert.equal(h.context.serviceResponseMatches({waitingBusinessSeconds:1000}),false);
 h.elements.responseFilter.value='late';assert.equal(h.context.serviceResponseMatches(waiting(0)),true);
});
