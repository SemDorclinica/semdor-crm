// Configurações → Atendimento (out/2026). A direção pediu configuração enxuta: uma página só, com a
// mensagem de boas-vindas, os setores (quem responde por cada um) e três regras, e um botão Salvar.
// Os lembretes ficam na aba deles; o expediente saiu.
(function(root){
 'use strict';
 const PRIORITY=[[0,'Sem prioridade'],[5,'5 minutos'],[10,'10 minutos'],[15,'15 minutos'],[30,'30 minutos'],[60,'1 hora']];
 const RETURN=[[0,'Desligado'],[1,'Até 1 dia'],[3,'Até 3 dias'],[7,'Até 7 dias'],[15,'Até 15 dias'],[30,'Até 30 dias']];
 // Os quatro setores pedidos pela direção. Quem já respondia pela mesma especialidade continua.
 const SEMDOR={greeting:'Olá, seja bem-vindo(a)!\n\nPara direcionarmos seu atendimento corretamente, informe qual opção deseja:',sectors:[
  {label:'Clínica SemDor',description:'Clínica da dor, bloqueio simpático venoso e infiltrações',specialtyCode:'ClinicaDaDor',group:'Clínica SemDor'},
  {label:'SemDor Acupuntura',description:'Acupuntura na Clínica SemDor',specialtyCode:'Acupuntura',group:'Clínica SemDor'},
  {label:'Clínica Mater Yang',description:'Infertilidade e suplementação para gestação',specialtyCode:'',group:'Clínica Mater Yang'},
  {label:'Outras especialidades',description:'Geriatria, ginecologia, psiquiatria e endocrinologia',specialtyCode:'',group:'Outras especialidades'}]};

 function warning(s){
  const covers=(s.coverAgentIds||[]).filter(id=>id!==s.agentId);
  if(!s.agentId&&!covers.length)return 'Sem responsável: a conversa fica livre para qualquer atendente.';
  if(s.agentId&&!covers.length)return 'Sem cobertura: quando a responsável estiver fora, a conversa espera no setor.';
  return '';
 }
 function preview(greeting,sectors){
  return String(greeting||'').trim()+'\n\n'+sectors.map((s,i)=>(i+1)+'. '+(s.label||'Novo setor')+(s.description?'\n'+s.description:'')).join('\n\n');
 }
 function preset(current){
  return SEMDOR.sectors.map(s=>{const old=current.find(o=>o.label===s.label)||(s.specialtyCode&&current.find(o=>o.specialtyCode===s.specialtyCode&&(o.agentId||(o.coverAgentIds||[]).length)));
   return {...s,agentId:old?.agentId||null,coverAgentIds:old?.coverAgentIds||[]};});
 }
 function fromConfig(config){return (config?.options||[]).map(o=>({label:o.label,description:o.description||'',agentId:o.agentId||null,coverAgentIds:o.coverAgentIds||[],specialtyCode:o.specialtyCode||'',group:o.group||''}));}

 function mount({host,esc,api,toast,refresh,run,state}){
  let version=-1,rulesVersion=-1,dirty=false;
  const opts=(list,value)=>list.map(([v,t])=>`<option value="${esc(v)}" ${String(v)===String(value)?'selected':''}>${esc(t)}</option>`).join('');
  function sectorRow(s,i,agents){
   const covers=(s.coverAgentIds||[]).filter(id=>id!==s.agentId),warn=warning(s);
   return `<li class="rs-sector" data-specialty="${esc(s.specialtyCode||'')}" data-group="${esc(s.group||'')}"><span class="rs-num" aria-hidden="true">${i+1}</span><div class="rs-fields">
    <div class="rs-row"><label>Nome no WhatsApp<input name="label" value="${esc(s.label)}" maxlength="24" required placeholder="Ex.: SemDor Acupuntura"></label><label>Descrição<input name="description" value="${esc(s.description||'')}" maxlength="72" placeholder="O que o paciente encontra neste setor"></label></div>
    <div class="rs-row"><label>Responsável<select name="agentId"><option value="">Sem responsável</option>${agents.map(a=>`<option value="${esc(a.id)}" ${a.id===s.agentId?'selected':''}>${esc(a.name)}</option>`).join('')}</select></label>
    <fieldset class="rs-cover"><legend>Cobertura</legend><div class="rs-chips">${agents.map(a=>`<label class="rs-chip"><input type="checkbox" name="cover" value="${esc(a.id)}" ${covers.includes(a.id)?'checked':''}><span>${esc(a.name)}</span></label>`).join('')}</div></fieldset></div>
    <p class="rs-warn" ${warn?'':'hidden'}>${esc(warn)}</p></div>
    <button type="button" class="icon-button rs-remove" data-rs-remove aria-label="Remover o setor ${esc(s.label||String(i+1))}" title="Remover setor">×</button></li>`;
  }
  function read(){
   const form=host.querySelector('form');
   const sectors=[...form.querySelectorAll('.rs-sector')].map(li=>({label:li.querySelector('[name=label]').value.trim(),description:li.querySelector('[name=description]').value.trim(),
    agentId:li.querySelector('[name=agentId]').value||null,coverAgentIds:[...li.querySelectorAll('[name=cover]:checked')].map(x=>x.value),specialtyCode:li.dataset.specialty||'',group:li.dataset.group||''}));
   return {menuEnabled:form.querySelector('[name=menuEnabled]').checked,greeting:form.querySelector('[name=greeting]').value,sectors,
    priority:Number(form.querySelector('[name=priority]').value),returnDays:Number(form.querySelector('[name=returnDays]').value),defaultSector:form.querySelector('[name=defaultSector]').value};
  }
  function draw(model){
   const s=state(),agents=s.agents||[],manage=s.canManage,rules=model.rules;
   host.innerHTML=`<form class="rs" novalidate>
    <div class="rs-head"><div><h2>Atendimento</h2><p class="muted">Como o paciente é recebido no WhatsApp e quem atende cada setor.</p></div><span class="pill ${model.menuEnabled?'green':''}" data-rs-state>${model.menuEnabled?'Menu ligado':'Menu desligado'}</span></div>
    ${manage?'':'<p class="rs-readonly">Somente a gestão altera estas configurações. Elas mostram como as conversas chegam até você.</p>'}
    <section class="surface rs-card"><div class="rs-card-head"><div><h3><span>1</span>Mensagem de boas-vindas</h3><p class="muted">Vai na primeira mensagem do paciente, com a lista dos setores.</p></div><label class="rs-switch"><input type="checkbox" name="menuEnabled" ${model.menuEnabled?'checked':''}><span>Ligado</span></label></div>
     <label class="rs-full">Mensagem<textarea name="greeting" rows="3" maxlength="700" required>${esc(model.greeting)}</textarea></label>
     <details class="rs-preview"><summary>Ver como o paciente recebe</summary><div class="rs-phone"><p class="rs-bubble" data-rs-preview></p><span class="rs-list-button">Ver opções</span></div></details></section>
    <section class="surface rs-card"><div class="rs-card-head"><div><h3><span>2</span>Setores e responsáveis</h3><p class="muted">A responsável recebe a conversa; a cobertura atende quando ela está fora.</p></div><div class="rs-actions"><button type="button" class="text-button" data-rs-preset>Usar os 4 setores da SemDor</button><button type="button" class="small-button" data-rs-add>+ Setor</button></div></div>
     <ol class="rs-sectors">${model.sectors.map((x,i)=>sectorRow(x,i,agents)).join('')}</ol></section>
    <section class="surface rs-card"><div class="rs-card-head"><div><h3><span>3</span>Regras</h3><p class="muted">Valem para toda a equipe.</p></div></div>
     <div class="rs-rules">
      <label>Tempo só da equipe do setor para assumir<select name="priority">${opts(PRIORITY,rules.sectorPriorityMinutes)}</select><small>Depois disso, qualquer atendente pode assumir.</small></label>
      <label>Paciente que volta depois de concluído<select name="returnDays">${opts(RETURN,rules.returnDays)}</select><small>Vai direto ao mesmo setor e a quem o atendeu, sem o menu.</small></label>
      <label>Quem pede atendente ou não escolhe vai para<select name="defaultSector" data-rs-default></select><small>O setor que recebe quem não escolheu.</small></label>
     </div>
     <p class="rs-note"><strong>Transferir:</strong> para um setor, a conversa vai na hora para a equipe dele; para uma pessoa, ela precisa aceitar.</p></section>
    <div class="rs-foot" ${manage?'':'hidden'}><span class="muted" role="status" data-rs-status>${dirty?'Alterações não salvas':'Tudo salvo'}</span><button type="submit" class="primary">Salvar</button></div>
   </form>`;
   if(!manage)host.querySelectorAll('input,select,textarea,[data-rs-add],[data-rs-preset],[data-rs-remove]').forEach(el=>el.disabled=true);
   refreshDerived(rules.defaultSector);
  }
  function refreshDerived(defaultSector){
   const form=host.querySelector('form');if(!form)return;const m=read(),sel=form.querySelector('[data-rs-default]'),keep=defaultSector??sel.value;
   sel.innerHTML='<option value="">Qualquer atendente</option>'+m.sectors.filter(s=>s.label).map(s=>`<option value="${esc(s.label)}">${esc(s.label)}</option>`).join('');
   sel.value=m.sectors.some(s=>s.label===keep)?keep:'';
   form.querySelector('[data-rs-preview]').textContent=preview(m.greeting,m.sectors);
   form.querySelectorAll('.rs-sector').forEach((li,i)=>{li.querySelector('.rs-num').textContent=String(i+1);const w=warning(m.sectors[i]),p=li.querySelector('.rs-warn');p.textContent=w;p.hidden=!w;});
   form.querySelector('[data-rs-add]').disabled=!state().canManage||m.sectors.length>=9;
   const pill=form.querySelector('[data-rs-state]');pill.textContent=m.menuEnabled?'Menu ligado':'Menu desligado';pill.className='pill '+(m.menuEnabled?'green':'');
  }
  function changed(){dirty=true;const st=host.querySelector('[data-rs-status]');if(st)st.textContent='Alterações não salvas';refreshDerived();}
  function render(){
   const s=state();if(!s.config)return;
   const rules=s.rules||{version:0,sectorPriorityMinutes:10,returnDays:7,defaultSector:''};
   if(dirty&&host.querySelector('form'))return;
   if(version===s.config.version&&rulesVersion===rules.version&&host.querySelector('form'))return;
   version=s.config.version;rulesVersion=rules.version;
   draw({menuEnabled:!!s.config.menuEnabled,greeting:s.config.greeting||'',sectors:fromConfig(s.config),rules});
  }
  host.addEventListener('input',changed);
  host.addEventListener('change',e=>{if(e.target.name==='agentId'){const li=e.target.closest('.rs-sector');const own=li.querySelector(`[name=cover][value="${CSS.escape(e.target.value)}"]`);if(own)own.checked=false;}changed();});
  host.addEventListener('click',e=>{
   const form=host.querySelector('form');if(!form||!state().canManage)return;
   if(e.target.closest('[data-rs-remove]')){const list=form.querySelector('.rs-sectors');if(list.children.length<=1){toast('O menu precisa de pelo menos um setor.');return;}e.target.closest('.rs-sector').remove();changed();}
   else if(e.target.closest('[data-rs-add]')){const m=read();if(m.sectors.length>=9)return;form.querySelector('.rs-sectors').insertAdjacentHTML('beforeend',sectorRow({label:'',description:'',agentId:null,coverAgentIds:[]},m.sectors.length,state().agents||[]));changed();form.querySelector('.rs-sector:last-child [name=label]').focus();}
   else if(e.target.closest('[data-rs-preset]')){const m=read();dirty=true;draw({menuEnabled:m.menuEnabled,greeting:SEMDOR.greeting,sectors:preset(m.sectors),rules:{sectorPriorityMinutes:m.priority,returnDays:m.returnDays,defaultSector:m.defaultSector}});toast('Os 4 setores da SemDor foram preenchidos. Confira os responsáveis e salve.');}
  });
  host.addEventListener('submit',e=>{e.preventDefault();const form=e.target;run(async()=>{
   const m=read();
   if(m.sectors.some(s=>!s.label)){form.querySelector('.rs-sector [name=label]:placeholder-shown')?.focus();throw Error('Dê um nome a cada setor.');}
   if(m.greeting.trim().length<5){form.querySelector('[name=greeting]').focus();throw Error('Escreva a mensagem de boas-vindas.');}
   const saved=await api('reception/menu',{version,menuEnabled:m.menuEnabled,greeting:m.greeting,options:m.sectors.map((s,i)=>({key:String(i+1),label:s.label,queue:'Recepção',agentId:s.agentId,specialtyCode:s.specialtyCode,description:s.description,coverAgentIds:s.coverAgentIds,group:s.group}))});
   version=saved.version;
   const rules=await api('reception/rules',{version:rulesVersion,sectorPriorityMinutes:m.priority,returnDays:m.returnDays,defaultSector:saved.options.some(o=>o.label===m.defaultSector)?m.defaultSector:''});
   rulesVersion=rules.version;dirty=false;version=-1;rulesVersion=-1;await refresh();toast(m.menuEnabled?'Atendimento salvo. O menu está ligado.':'Atendimento salvo. O menu está desligado.');
  });});
  return {render,isDirty:()=>dirty};
 }
 const exported={mount,warning,preview,preset,fromConfig};
 if(typeof module!=='undefined')module.exports=exported;root.SemDorReceptionSettings=exported;
})(globalThis);
