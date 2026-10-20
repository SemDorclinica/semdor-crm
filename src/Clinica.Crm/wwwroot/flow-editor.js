(function(root){
 'use strict';
 function mount({$,snapshot}){
  const form=$('clinicFlowForm'),section=$('page-automation');
  const create=(tag,cls,markup)=>{const el=document.createElement(tag);el.className=cls;if(markup)el.innerHTML=markup;return el;};
  const tabs=create('div','flow-workspace-tabs','<button type="button" data-flowtab="visual" aria-pressed="true">Atendimento</button><button type="button" data-flowtab="hours" aria-pressed="false">Expediente</button><button type="button" data-flowtab="reminders" aria-pressed="false">Lembretes e confirmações</button>');
  tabs.setAttribute('aria-label','Configuração do atendimento');section.querySelector('.page-heading').after(tabs);
  const grid=form.querySelector('.clinic-flow-grid'),phone=grid.querySelector('.flow-phone');
  const steps=create('div','flow-two-steps');
  const greeting=create('section','flow-step-card flow-greeting-step','<div class="flow-step-heading"><span>1</span><div><h3>Mensagem inicial</h3><p>Como o paciente é recebido no WhatsApp.</p></div></div>');
  greeting.append($('flowGreeting').closest('label'),form.querySelector('.menu-format'));
  greeting.insertAdjacentHTML('beforeend','<p class="muted">Até três opções curtas aparecem como botões. Mais opções abrem uma lista.</p>');
  const choices=create('section','flow-step-card flow-choices-step','<div class="flow-step-heading"><span>2</span><div><h3>Opções e especialidades</h3><p>Edite a escolha do paciente e quem recebe o atendimento.</p></div><small id="flowOptionCount"></small></div><div class="flow-choice-actions"></div>');
  choices.querySelector('.flow-choice-actions').append($('useReceptionPreset'),$('addFlowOption'));
  choices.append($('flowOptions'),$('flowSubmenus'));
  choices.insertAdjacentHTML('beforeend','<p class="flow-coverage-note">Nas folgas e ausências, o atendimento vai para uma pessoa de cobertura disponível. Sem ninguém disponível, aguardará e será distribuído automaticamente quando alguém retornar.</p>');
  steps.append(greeting,choices);grid.replaceWith(steps);
  form.classList.add('flow-editor-form');
  form.querySelector('.section-heading h2').textContent='Atendimento em duas etapas';form.querySelector('.section-heading p').textContent='Receba o paciente e encaminhe pela especialidade.';
  for(const child of [...form.children])if(child.matches('p.muted')&&child!==$('flowSaveStatus'))child.remove();
  const preview=create('button','flow-preview-button');preview.type='button';preview.textContent='Prévia do WhatsApp';form.querySelector('.section-heading').append(preview);
  const dialog=create('dialog','flow-preview-dialog','<div class="dialog-heading"><h2>Visão do paciente</h2><button type="button" aria-label="Fechar prévia">×</button></div>');dialog.id='flowPreviewDialog';dialog.append(phone);document.body.append(dialog);preview.addEventListener('click',()=>dialog.showModal());dialog.querySelector('button').addEventListener('click',()=>dialog.close());
  const footer=create('div','flow-editor-footer');footer.append($('flowSaveStatus'),form.querySelector(':scope > .dialog-actions'));form.append(footer);
  const reminders=form.querySelector('.flow-reminders'),hours=$('receptionHoursForm');
  let active='visual',selected=undefined,nextId=0;
  // Sem WhatsApp (out/2026) não há menu nem lembrete do CRM: só o expediente da recepção vale.
  function mode(value){if(document.body.classList.contains('whatsapp-off'))value='hours';active=value;steps.hidden=value!=='visual';reminders.hidden=value!=='reminders';hours.classList.toggle('flow-hours-inactive',value!=='hours');form.classList.toggle('flow-form-inactive',value==='hours');tabs.querySelectorAll('button').forEach(b=>b.setAttribute('aria-pressed',String(b.dataset.flowtab===value)));}
  tabs.addEventListener('click',e=>{const b=e.target.closest('[data-flowtab]');if(b)mode(b.dataset.flowtab);});
  function rows(){return [...steps.querySelectorAll('.flow-option')];}
  function select(row){selected=row;for(const item of rows()){const open=item===selected;item.querySelector('.flow-option-fields').hidden=!open;item.querySelector('.flow-option-toggle').setAttribute('aria-expanded',String(open));item.classList.toggle('is-editing',open);}}
  function update(){
   const data=snapshot(),names=new Map(data.agents.map(a=>[a.id,a.name])),specialties=new Map(data.specialties.map(s=>[s.code,s.name]));
   const items=rows();if(selected===undefined||(selected&&!items.includes(selected)))selected=items[0]||null;
   for(const row of items){
    if(!row.querySelector('.flow-option-toggle')){
     const fields=create('div','flow-option-fields');fields.id='flowOptionFields'+(++nextId);fields.append(...row.children);
     const toggle=create('button','flow-option-toggle','<span class="flow-option-number"></span><span class="flow-option-summary"><strong></strong><small></small></span><span class="flow-option-state"></span><span class="flow-option-chevron" aria-hidden="true">⌄</span>');toggle.type='button';toggle.setAttribute('aria-controls',fields.id);
     toggle.addEventListener('click',()=>select(selected===row?null:row));row.append(toggle,fields);
     row.querySelector('[data-removeflow]').setAttribute('aria-label','Remover esta opção');
    }
    const label=row.querySelector('[data-flowlabel]').value||'Nova opção',code=row.querySelector('[data-flowspecialty]').value,primary=row.querySelector('[data-flowagent]').value,covers=[...row.querySelectorAll('[data-flowcover]:checked')].filter(el=>el.value!==primary),submenu=row.querySelector('[data-flowsubmenu]').value;
    const assigned=!!primary||covers.length>0,warning=!submenu&&(!assigned||(primary?covers.length===0:covers.length<2));
    row.querySelector('.flow-option-number').textContent=row.querySelector('[data-flowkey]').value;
    row.querySelector('.flow-option-summary strong').textContent=label;
    row.querySelector('.flow-option-summary small').textContent=submenu?'Abre outra etapa':(specialties.get(code)||'Atendimento geral')+' · '+(primary?(names.get(primary)||primary):covers.length?'Distribuição entre responsáveis':'Definir responsáveis');
    row.querySelector('.flow-option-state').textContent=warning?'Pendente':covers.length?covers.length+' de cobertura':'Configurado';
    row.querySelector('.flow-option-state').classList.toggle('pending',warning);
   }
   select(selected);$('flowOptionCount').textContent=data.config.options.length+' de 9 opções';$('addFlowOption').disabled=data.config.options.length>=9;
  }
  let validationTarget=null;
  form.addEventListener('invalid',e=>{e.preventDefault();if(validationTarget)return;validationTarget=e.target;const row=e.target.closest('.flow-option'),page=e.target.closest('[data-flowpage]');if(row){mode('visual');if(page)page.open=true;select(row);}else if(e.target.closest('.flow-reminders'))mode('reminders');else{mode('visual');if(page)page.open=true;}requestAnimationFrame(()=>{validationTarget.focus();validationTarget=null;});},{capture:true});
  mode(active);return {update,mode,selectLast(){const row=$('flowOptions').lastElementChild;if(row){select(row);row.querySelector('[data-flowlabel]').focus();}}};
 }
 const api={mount};if(typeof module!=='undefined')module.exports=api;root.SemDorFlowEditor=api;
})(globalThis);
