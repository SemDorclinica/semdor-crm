(function(root){
 'use strict';
 const escape=value=>String(value??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
 // The diagram represents the persisted menu tree, including older nested menus.
 // Positions are presentation only; moving a node never changes its destination.
 function diagram(config,agents=[]){
  const names=new Map(agents.map(a=>[a.id,a.name]));
  const pages=[{id:'root',title:'Escolha a especialidade',greeting:config.greeting,options:config.options||[]},...(config.submenus||[])];
  const nodes=[],edges=[];let height=0;
  for(const [column,page] of pages.entries()){
   const base=column*900,span=Math.max(360,page.options.length*78+35);
   nodes.push({id:'greeting:'+page.id,type:'greeting',page:page.id,title:column?page.title:'Boas-vindas',text:page.greeting||'Escreva a mensagem inicial',x:base+25,y:span/2-70,w:220,h:140});
   nodes.push({id:'menu:'+page.id,type:'menu',page:page.id,title:page.title,options:page.options,x:base+300,y:span/2-(page.options.length*45+76)/2,w:250,h:page.options.length*45+76});
   edges.push({from:'greeting:'+page.id,to:'menu:'+page.id});
   page.options.forEach((o,index)=>{
    const id='route:'+page.id+':'+index,cover=[...new Set(o.coverAgentIds||[])].filter(a=>a!==o.agentId),assigned=!!o.agentId||cover.length>0;
    nodes.push({id,type:'route',page:page.id,index,title:o.label||'Nova especialidade',key:o.key,text:o.submenuId?'Abrir outra etapa':o.agentId?(names.get(o.agentId)||o.agentId):cover.length?'Distribuição entre responsáveis':'Definir responsáveis',detail:o.submenuId?'Menu de atendimento':cover.length?cover.length+' pessoa'+(cover.length>1?'s':'')+' de cobertura':assigned?'Sem cobertura para ausências':'Aguardará até configurar',warning:!o.submenuId&&(!assigned||(o.agentId?cover.length===0:cover.length<2)),x:base+630,y:25+index*78,w:240,h:72});
    edges.push({from:'menu:'+page.id,to:id,port:index});
    if(o.submenuId&&pages.some(p=>p.id===o.submenuId))edges.push({from:id,to:'greeting:'+o.submenuId,branch:true});
   });height=Math.max(height,span);
  }
  return {nodes,edges,width:pages.length*900,height};
 }
 function mount({$,snapshot}){
  const form=$('clinicFlowForm'),section=$('page-automation');
  const create=(tag,cls,markup)=>{const el=document.createElement(tag);el.className=cls;if(markup)el.innerHTML=markup;return el;};
  const tabs=create('div','flow-workspace-tabs','<button type="button" data-flowtab="visual" aria-pressed="true">Fluxo visual</button><button type="button" data-flowtab="hours" aria-pressed="false">Expediente</button><button type="button" data-flowtab="reminders" aria-pressed="false">Agenda e lembretes</button>');
  tabs.setAttribute('aria-label','Configuração do atendimento');section.querySelector('.page-heading').after(tabs);
  const grid=form.querySelector('.clinic-flow-grid'),content=grid.firstElementChild,phone=grid.querySelector('.flow-phone');
  const greeting=create('div','flow-inspector-greeting');greeting.append($('flowGreeting').closest('label'),form.querySelector('.menu-format'));greeting.insertAdjacentHTML('beforeend','<p class="muted">Até três opções curtas aparecem como botões. Mais opções abrem uma lista no WhatsApp.</p>');
  const menu=create('div','flow-inspector-menu');menu.append($('useReceptionPreset'),$('addFlowOption'));menu.insertAdjacentHTML('beforeend','<p class="muted">Cada opção conecta o paciente aos responsáveis pela especialidade. Selecione um destino no mapa para configurar.</p>');
  const inspector=create('aside','flow-inspector','<label class="flow-step-picker">Editar etapa<select id="flowStepPicker" aria-label="Selecionar etapa do fluxo"></select></label><div class="flow-inspector-heading"><span id="flowInspectorType">MENSAGEM</span><h3 id="flowInspectorTitle">Boas-vindas</h3><p id="flowInspectorCaption">Edite esta etapa do atendimento.</p></div>');inspector.setAttribute('aria-label','Editar etapa selecionada');inspector.append(greeting,menu,$('flowOptions'),$('flowSubmenus'));
  const visual=create('div','flow-visual');
  const canvas=create('div','flow-canvas','<div class="flow-canvas-caption"><span>SEMDOR · JORNADA DO PACIENTE</span><small>Selecione um nó para editar · arraste para organizar</small></div><div class="flow-viewport" tabindex="0" aria-label="Mapa do fluxo de atendimento"><div class="flow-stage"><svg class="flow-connections" aria-hidden="true"></svg><div class="flow-nodes"></div></div></div><div class="flow-canvas-tools"><button type="button" data-flowzoom="out" aria-label="Diminuir zoom">−</button><span class="flow-zoom">100%</span><button type="button" data-flowzoom="in" aria-label="Aumentar zoom">+</button><button type="button" data-flowzoom="fit">Enquadrar</button><button type="button" data-flowzoom="reset">Organizar</button></div><div class="flow-map-legend"><span></span> Encaminhamento automático <b>!</b> Configuração pendente</div>');
  visual.append(canvas,inspector);grid.replaceWith(visual);content.remove();
  form.classList.add('flow-editor-form');
  form.querySelector('.section-heading h2').textContent='Fluxo de atendimento';form.querySelector('.section-heading p').textContent='Da primeira mensagem ao responsável pela especialidade.';
  // Replace the long format explanation; the control lives in its node inspector.
  for(const child of [...form.children])if(child.matches('p.muted')&&child!==$('flowSaveStatus'))child.remove();
  const preview=create('button','flow-preview-button');preview.type='button';preview.textContent='Prévia do WhatsApp';form.querySelector('.section-heading').append(preview);
  const dialog=create('dialog','flow-preview-dialog','<div class="dialog-heading"><h2>Visão do paciente</h2><button type="button" aria-label="Fechar prévia">×</button></div>');dialog.id='flowPreviewDialog';dialog.append(phone);document.body.append(dialog);preview.addEventListener('click',()=>dialog.showModal());dialog.querySelector('button').addEventListener('click',()=>dialog.close());
  const footer=create('div','flow-editor-footer');footer.append($('flowSaveStatus'),form.querySelector(':scope > .dialog-actions'));form.append(footer);
  const reminders=form.querySelector('.flow-reminders'),hours=$('receptionHoursForm');
  const viewport=canvas.querySelector('.flow-viewport'),stage=canvas.querySelector('.flow-stage'),layer=canvas.querySelector('.flow-nodes'),svg=canvas.querySelector('svg');
  let model={nodes:[],edges:[],width:900,height:800},selected='greeting:root',zoom=1,active='visual',initialized=false,drag=null,suppressClick=false;
  const positions=new Map();
  function mode(value){active=value;visual.hidden=value!=='visual';reminders.hidden=value!=='reminders';hours.classList.toggle('flow-hours-inactive',value!=='hours');form.classList.toggle('flow-form-inactive',value==='hours');tabs.querySelectorAll('button').forEach(b=>b.setAttribute('aria-pressed',String(b.dataset.flowtab===value)));if(value==='visual')requestAnimationFrame(()=>{if(!initialized&&viewport.clientWidth)fit();});}
  tabs.addEventListener('click',e=>{const b=e.target.closest('[data-flowtab]');if(b)mode(b.dataset.flowtab);});
  function coordinates(node){return {...node,...positions.get(node.id)};}
  function connections(){svg.setAttribute('viewBox',`0 0 ${model.width} ${model.height}`);svg.innerHTML=model.edges.map(edge=>{const a=coordinates(model.nodes.find(n=>n.id===edge.from)),b=coordinates(model.nodes.find(n=>n.id===edge.to));const x=a.x+a.w,y=edge.port===undefined?a.y+a.h/2:a.y+86.5+edge.port*45,tx=b.x,ty=b.y+b.h/2;return `<path class="${edge.branch?'flow-branch':''}" d="M ${x} ${y} C ${x+42} ${y}, ${tx-42} ${ty}, ${tx} ${ty}"/><circle cx="${tx}" cy="${ty}" r="3"/>`;}).join('');}
  function scale(value){zoom=Math.max(.35,Math.min(1.5,value));stage.style.width=model.width*zoom+'px';stage.style.height=model.height*zoom+'px';layer.style.width=svg.style.width=model.width+'px';layer.style.height=svg.style.height=model.height+'px';layer.style.transform=svg.style.transform=`scale(${zoom})`;canvas.querySelector('.flow-zoom').textContent=Math.round(zoom*100)+'%';}
  function fit(){scale(Math.min(1,(viewport.clientWidth-36)/model.width,(viewport.clientHeight-140)/model.height));viewport.scrollTo(0,0);initialized=true;}
  function rowFor(node){const container=node.page==='root'?$('flowOptions'):[...$('flowSubmenus').children].find(el=>el.dataset.flowpage===node.page)?.querySelector('[data-pageoptions]');return container?.children[node.index];}
  function select(id){selected=id;const node=model.nodes.find(n=>n.id===id)||model.nodes[0];if(!node)return;selected=node.id;greeting.hidden=node.type!=='greeting'||node.page!=='root';menu.hidden=node.type!=='menu'||node.page!=='root';$('flowOptions').hidden=!(node.type==='route'&&node.page==='root');$('flowSubmenus').hidden=node.page==='root';[...$('flowOptions').children].forEach((row,i)=>row.hidden=node.type!=='route'||i!==node.index);
   for(const page of $('flowSubmenus').children){page.hidden=page.dataset.flowpage!==node.page;page.open=true;page.querySelector('[data-pagegreeting]').closest('label').hidden=node.type!=='greeting';[...page.querySelector('[data-pageoptions]').children].forEach((row,i)=>row.hidden=node.type!=='route'||i!==node.index);page.querySelector('[data-addflowpage]').hidden=node.type!=='menu';}
   $('flowStepPicker').value=selected;$('flowInspectorType').textContent=({greeting:'MENSAGEM INICIAL',menu:'ESCOLHAS DO PACIENTE',route:'ENCAMINHAMENTO'})[node.type];$('flowInspectorTitle').textContent=node.title;$('flowInspectorCaption').textContent=node.type==='route'?'Defina a especialidade e quem atende, inclusive nas folgas.':node.type==='menu'?'As escolhas do paciente definem o próximo passo.':'A primeira mensagem que o paciente recebe.';
   layer.querySelectorAll('[data-flownode]').forEach(el=>{el.classList.toggle('selected',el.dataset.flownode===selected);el.setAttribute('aria-pressed',String(el.dataset.flownode===selected));});
  }
  function update(){const data=snapshot();model=diagram(data.config,data.agents);model.nodes=model.nodes.map(coordinates);$('flowStepPicker').innerHTML=model.nodes.map(n=>`<option value="${escape(n.id)}">${escape(n.title)}</option>`).join('');for(const node of model.nodes){model.width=Math.max(model.width,node.x+node.w+30);model.height=Math.max(model.height,node.y+node.h+30);}layer.innerHTML=model.nodes.map(n=>`<div class="flow-node flow-node-${n.type} ${n.warning?'needs-setup':''}"><button type="button" data-flownode="${escape(n.id)}" aria-label="Editar ${escape(n.title)}"><span class="flow-node-icon">${n.type==='greeting'?'↗':n.type==='menu'?'☷':escape(n.key)}</span><span class="flow-node-copy"><small>${n.type==='greeting'?'01 · MENSAGEM':n.type==='menu'?'02 · ESCOLHA':'03 · RESPONSÁVEIS'}</small><strong>${escape(n.title)}</strong>${n.type!=='menu'?`<span>${escape(n.text)}</span>`:''}${n.type==='route'?`<em>${escape(n.detail)}</em>`:''}</span></button>${n.type==='menu'?`<div class="flow-menu-ports">${n.options.map((o,i)=>`<button type="button" data-flowchoice="route:${escape(n.page)}:${i}" aria-label="Editar destino ${escape(o.label||'Nova especialidade')}"><span>${escape(o.key)}</span>${escape(o.label||'Nova especialidade')}<i></i></button>`).join('')}</div>`:''}</div>`).join('');[...layer.children].forEach((el,i)=>{const n=model.nodes[i];el.style.left=n.x+'px';el.style.top=n.y+'px';el.style.width=n.w+'px';el.style.height=n.h+'px';});connections();scale(zoom);select(selected);$('addFlowOption').disabled=(data.config.options||[]).length>=9;requestAnimationFrame(()=>{if(active==='visual'&&!initialized&&viewport.clientWidth)fit();});}
  $('flowStepPicker').addEventListener('input',e=>e.stopPropagation());
  $('flowStepPicker').addEventListener('change',()=>select($('flowStepPicker').value));
  canvas.addEventListener('click',e=>{if(suppressClick){suppressClick=false;return;}const b=e.target.closest('[data-flownode],[data-flowchoice]');if(b){select(b.dataset.flownode||b.dataset.flowchoice);return;}const z=e.target.closest('[data-flowzoom]')?.dataset.flowzoom;if(z==='fit')fit();if(z==='reset'){positions.clear();update();fit();}if(z==='in')scale(zoom+.1);if(z==='out')scale(zoom-.1);});
  viewport.addEventListener('pointerdown',e=>{if(e.button!==0||e.pointerType==='touch')return;const node=e.target.closest('.flow-node'),button=e.target.closest('[data-flownode]');if(node&&!button)return;drag={id:button?.dataset.flownode,startX:e.clientX,startY:e.clientY,scrollX:viewport.scrollLeft,scrollY:viewport.scrollTop,node,origin:button?coordinates(model.nodes.find(n=>n.id===button.dataset.flownode)):null,moved:false};viewport.setPointerCapture(e.pointerId);});
  viewport.addEventListener('pointermove',e=>{if(!drag)return;const dx=e.clientX-drag.startX,dy=e.clientY-drag.startY;if(Math.abs(dx)+Math.abs(dy)<5&&!drag.moved)return;drag.moved=true;if(drag.id){const point={x:Math.max(0,drag.origin.x+dx/zoom),y:Math.max(0,drag.origin.y+dy/zoom)};positions.set(drag.id,point);drag.node.style.left=point.x+'px';drag.node.style.top=point.y+'px';connections();}else{viewport.scrollLeft=drag.scrollX-dx;viewport.scrollTop=drag.scrollY-dy;}});
  viewport.addEventListener('pointerup',()=>{if(drag?.moved){suppressClick=true;setTimeout(()=>{suppressClick=false;},0);if(drag.id){select(drag.id);update();}}else if(drag?.id)select(drag.id);drag=null;});viewport.addEventListener('pointercancel',()=>drag=null);
  viewport.addEventListener('wheel',e=>{if(!e.ctrlKey)return;e.preventDefault();scale(zoom+(e.deltaY<0?.05:-.05));},{passive:false});
  let validationTarget=null;
  form.addEventListener('invalid',e=>{e.preventDefault();if(validationTarget)return;validationTarget=e.target;const row=e.target.closest('.flow-option'),page=e.target.closest('[data-flowpage]');if(row){mode('visual');const parent=row.parentElement;select('route:'+(page?.dataset.flowpage||'root')+':'+[...parent.children].indexOf(row));}else if(e.target.closest('.flow-reminders'))mode('reminders');else{mode('visual');select('greeting:'+(page?.dataset.flowpage||'root'));}requestAnimationFrame(()=>{validationTarget.focus();validationTarget=null;});},{capture:true});
  const observer=new ResizeObserver(()=>{if(active==='visual'&&!initialized&&viewport.clientWidth)fit();});observer.observe(viewport);
  mode('visual');return {update,select,mode,selectLast(){select('route:root:'+($('flowOptions').children.length-1));}};
 }
 const api={diagram,mount};if(typeof module!=='undefined')module.exports=api;root.SemDorFlowEditor=api;
})(globalThis);
