// Configurações → Atendimento (out/2026). A direção pediu configuração enxuta: uma página só, com a
// mensagem de boas-vindas e as opções da saudação, e um botão Salvar. Os lembretes ficam na aba deles.
// Caixa única (dez/2026): cada opção é só um FILTRO da lista de conversas. Saíram o responsável, a
// cobertura e as regras (vez do setor, retorno e setor padrão): uma secretária responde o WhatsApp inteiro.
(function(root){
 'use strict';
 // As quatro opções pedidas pela direção.
 const SEMDOR={greeting:'Olá, seja bem-vindo(a)!\n\nPara direcionarmos seu atendimento corretamente, informe qual opção deseja:',sectors:[
  {label:'Clínica SemDor',description:'Clínica da dor, bloqueio simpático venoso e infiltrações',specialtyCode:'ClinicaDaDor',group:'Clínica SemDor'},
  {label:'SemDor Acupuntura',description:'Acupuntura na Clínica SemDor',specialtyCode:'Acupuntura',group:'Clínica SemDor'},
  {label:'Clínica Mater Yang',description:'Infertilidade e suplementação para gestação',specialtyCode:'',group:'Clínica Mater Yang'},
  {label:'Outras especialidades',description:'Geriatria, ginecologia, psiquiatria e endocrinologia',specialtyCode:'',group:'Outras especialidades'}]};

 function preview(greeting,sectors){
  return String(greeting||'').trim()+'\n\n'+sectors.map((s,i)=>(i+1)+'. '+(s.label||'Nova opção')+(s.description?'\n'+s.description:'')).join('\n\n');
 }
 /** O filtro em que a conversa aparece quando o paciente escolhe a opção. */
 function filterHint(label){return label?'A conversa aparece no filtro «'+label+'» da lista.':'Dê um nome: ele vira o filtro da lista.';}
 function preset(){return SEMDOR.sectors.map(s=>({...s}));}
 function fromConfig(config){return (config?.options||[]).map(o=>({label:o.label,description:o.description||'',specialtyCode:o.specialtyCode||'',group:o.group||''}));}

 function mount({host,esc,api,toast,refresh,run,state}){
  let version=-1,dirty=false;
  function sectorRow(s,i){
   return `<li class="rs-sector" data-specialty="${esc(s.specialtyCode||'')}" data-group="${esc(s.group||'')}"><span class="rs-num" aria-hidden="true">${i+1}</span><div class="rs-fields">
    <div class="rs-row"><label>Nome no WhatsApp<input name="label" value="${esc(s.label)}" maxlength="24" required placeholder="Ex.: SemDor Acupuntura"></label><label>Descrição<input name="description" value="${esc(s.description||'')}" maxlength="72" placeholder="O que o paciente encontra nesta opção"></label></div>
    <p class="rs-filter" data-rs-filter>${esc(filterHint(s.label))}</p></div>
    <button type="button" class="icon-button rs-remove" data-rs-remove aria-label="Remover a opção ${esc(s.label||String(i+1))}" title="Remover opção">×</button></li>`;
  }
  function read(){
   const form=host.querySelector('form');
   const sectors=[...form.querySelectorAll('.rs-sector')].map(li=>({label:li.querySelector('[name=label]').value.trim(),description:li.querySelector('[name=description]').value.trim(),
    specialtyCode:li.dataset.specialty||'',group:li.dataset.group||''}));
   return {menuEnabled:form.querySelector('[name=menuEnabled]').checked,greeting:form.querySelector('[name=greeting]').value,sectors};
  }
  function draw(model){
   const manage=state().canManage;
   host.innerHTML=`<form class="rs" novalidate>
    <div class="rs-head"><div><h2>Atendimento</h2><p class="muted">Como o paciente é recebido no WhatsApp e em que filtro a conversa aparece.</p></div><span class="pill ${model.menuEnabled?'green':''}" data-rs-state>${model.menuEnabled?'Menu ligado':'Menu desligado'}</span></div>
    ${manage?'':'<p class="rs-readonly">Somente a gestão altera estas configurações. Elas mostram como as conversas chegam até você.</p>'}
    <section class="surface rs-card"><div class="rs-card-head"><div><h3><span>1</span>Mensagem de boas-vindas</h3><p class="muted">Vai na primeira mensagem do paciente, com a lista das opções.</p></div><label class="rs-switch"><input type="checkbox" name="menuEnabled" ${model.menuEnabled?'checked':''}><span>Ligado</span></label></div>
     <label class="rs-full">Mensagem<textarea name="greeting" rows="3" maxlength="700" required>${esc(model.greeting)}</textarea></label>
     <details class="rs-preview"><summary>Ver como o paciente recebe</summary><div class="rs-phone"><p class="rs-bubble" data-rs-preview></p><span class="rs-list-button">Ver opções</span></div></details></section>
    <section class="surface rs-card"><div class="rs-card-head"><div><h3><span>2</span>Opções da saudação</h3><p class="muted">Cada opção vira um filtro na lista de conversas. Ninguém recebe a conversa sozinho.</p></div><div class="rs-actions"><button type="button" class="text-button" data-rs-preset>Usar as 4 opções da SemDor</button><button type="button" class="small-button" data-rs-add>+ Opção</button></div></div>
     <ol class="rs-sectors">${model.sectors.map((x,i)=>sectorRow(x,i)).join('')}</ol>
     <p class="rs-note"><strong>Paciente que volta:</strong> em até 24 h depois de resolvida, a conversa segue na mesma opção, sem a saudação. Depois disso, ele recebe a saudação e escolhe de novo.</p></section>
    <div class="rs-foot" ${manage?'':'hidden'}><span class="muted" role="status" data-rs-status>${dirty?'Alterações não salvas':'Tudo salvo'}</span><button type="submit" class="primary">Salvar</button></div>
   </form>`;
   if(!manage)host.querySelectorAll('input,textarea,[data-rs-add],[data-rs-preset],[data-rs-remove]').forEach(el=>el.disabled=true);
   refreshDerived();
  }
  function refreshDerived(){
   const form=host.querySelector('form');if(!form)return;const m=read();
   form.querySelector('[data-rs-preview]').textContent=preview(m.greeting,m.sectors);
   form.querySelectorAll('.rs-sector').forEach((li,i)=>{li.querySelector('.rs-num').textContent=String(i+1);li.querySelector('[data-rs-filter]').textContent=filterHint(m.sectors[i].label);});
   form.querySelector('[data-rs-add]').disabled=!state().canManage||m.sectors.length>=9;
   const pill=form.querySelector('[data-rs-state]');pill.textContent=m.menuEnabled?'Menu ligado':'Menu desligado';pill.className='pill '+(m.menuEnabled?'green':'');
  }
  function changed(){dirty=true;const st=host.querySelector('[data-rs-status]');if(st)st.textContent='Alterações não salvas';refreshDerived();}
  function render(){
   const s=state();if(!s.config)return;
   if(dirty&&host.querySelector('form'))return;
   if(version===s.config.version&&host.querySelector('form'))return;
   version=s.config.version;
   draw({menuEnabled:!!s.config.menuEnabled,greeting:s.config.greeting||'',sectors:fromConfig(s.config)});
  }
  host.addEventListener('input',changed);
  host.addEventListener('change',changed);
  host.addEventListener('click',e=>{
   const form=host.querySelector('form');if(!form||!state().canManage)return;
   if(e.target.closest('[data-rs-remove]')){const list=form.querySelector('.rs-sectors');if(list.children.length<=1){toast('A saudação precisa de pelo menos uma opção.');return;}e.target.closest('.rs-sector').remove();changed();}
   else if(e.target.closest('[data-rs-add]')){const m=read();if(m.sectors.length>=9)return;form.querySelector('.rs-sectors').insertAdjacentHTML('beforeend',sectorRow({label:'',description:''},m.sectors.length));changed();form.querySelector('.rs-sector:last-child [name=label]').focus();}
   else if(e.target.closest('[data-rs-preset]')){const m=read();dirty=true;draw({menuEnabled:m.menuEnabled,greeting:SEMDOR.greeting,sectors:preset()});toast('As 4 opções da SemDor foram preenchidas. Confira e salve.');}
  });
  host.addEventListener('submit',e=>{e.preventDefault();const form=e.target;run(async()=>{
   const m=read();
   if(m.sectors.some(s=>!s.label)){form.querySelector('.rs-sector [name=label]:placeholder-shown')?.focus();throw Error('Dê um nome a cada opção.');}
   if(m.greeting.trim().length<5){form.querySelector('[name=greeting]').focus();throw Error('Escreva a mensagem de boas-vindas.');}
   await api('reception/menu',{version,menuEnabled:m.menuEnabled,greeting:m.greeting,options:m.sectors.map((s,i)=>({key:String(i+1),label:s.label,queue:'Recepção',agentId:null,specialtyCode:s.specialtyCode,description:s.description,coverAgentIds:[],group:s.group}))});
   dirty=false;version=-1;await refresh();toast(m.menuEnabled?'Atendimento salvo. O menu está ligado.':'Atendimento salvo. O menu está desligado.');
  });});
  return {render,isDirty:()=>dirty};
 }
 const exported={mount,preview,preset,fromConfig,filterHint};
 if(typeof module!=='undefined')module.exports=exported;root.SemDorReceptionSettings=exported;
})(globalThis);
