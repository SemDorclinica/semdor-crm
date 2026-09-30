'use strict';
const {test}=require('node:test'),assert=require('node:assert/strict'),vm=require('node:vm'),fs=require('node:fs');
const source=fs.readFileSync('src/Clinica.Crm/wwwroot/app.js','utf8');
const block=source.slice(source.indexOf('let clinicalDispatchEpoch=0;'),source.indexOf("on('refreshClinicalDispatches'"));
function harness(api){
 const elements={};const el=id=>elements[id]??={value:'',textContent:'',markup:''};
 const ctx={api,page:'dispatches',session:{agentId:'ana'},$:el,html:(id,text)=>el(id).markup=text,norm:String,date:String,empty:()=>'',esc:v=>String(v??'').replaceAll('<','&lt;').replaceAll('>','&gt;')};
 vm.createContext(ctx);vm.runInContext(block,ctx);return {ctx,el};
}
const item={request:{name:'<img src=x>',source:'EntregaAoPaciente',fileName:'atestado.pdf',channel:'whatsapp',createdAt:'today'},state:'accepted',detail:'Ainda sem comprovante de entrega'};
test('dispatch list escapes patient data and distinguishes acceptance from delivery',async()=>{
 const h=harness(async()=>({enabled:true,status:'Fila consultada',items:[item]}));await h.ctx.renderClinicalDispatches();
 assert.match(h.el('clinicalDispatchList').markup,/&lt;img/);assert.doesNotMatch(h.el('clinicalDispatchList').markup,/<img/);
 assert.match(h.el('clinicalDispatchList').markup,/Aceito pelo provedor/);assert.match(h.el('clinicalDispatchList').markup,/Ainda sem comprovante/);
});
test('stale dispatch response cannot overwrite a newer search or refresh',async()=>{
 let release,n=0;const h=harness(async()=>++n===1?new Promise(r=>release=r):{enabled:false,status:'Novo resultado',items:[]});
 const old=h.ctx.renderClinicalDispatches();await h.ctx.renderClinicalDispatches();release({enabled:true,status:'Antigo',items:[item]});await old;
 assert.equal(h.el('clinicalDispatchList').markup,'');assert.match(h.el('clinicalDispatchStatus').textContent,/Novo resultado/);
});
test('logout invalidates pending dispatch rendering',async()=>{
 let release;const h=harness(async()=>new Promise(r=>release=r));const work=h.ctx.renderClinicalDispatches();
 vm.runInContext('clinicalDispatchEpoch++;session={};',h.ctx);release({enabled:true,status:'Old session',items:[item]});await work;
 assert.equal(h.el('clinicalDispatchList').markup,'');assert.match(source,/clinicalDispatchEpoch\+\+;html\('clinicalDispatchList',''\)/);
});
