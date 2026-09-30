(function(root){
'use strict';
const labels={'needs-reply':'Precisa de resposta','waiting-patient':'Aguardando paciente','waiting-team':'Aguardando equipe',later:'Retomar depois'};
function historyMatches(message,kind){return kind==='notes'?message.direction==='note':kind==='messages'?message.direction!=='note':kind==='attachments'?message.direction!=='note'&&!!(message.attachmentId||message.mediaUrl||message.fileName):true;}
function followupLabel(c,now=Date.now()){return c.resumeAt&&Date.parse(c.resumeAt)<=now?'Retorno vencido':labels[c.followupState]||labels['needs-reply'];}
function mount(ctx){
 const {$,esc,html,api,run,refresh,toast,agent,date,own,current,session,open,renderDetail}=ctx;
 let attention={transfers:[],items:[]},attentionOwner=null,attentionBusy=false,viewBusy=false,lastView=null,lastBeat=0,epoch=0;
 const tabId=crypto.randomUUID();
 document.body.insertAdjacentHTML('beforeend',`<dialog id="conversationAttentionDialog" class="conversation-attention-dialog"><div class="dialog-heading"><h2>Precisa da minha atenção</h2><button type="button" data-dismiss="conversationAttentionDialog" aria-label="Fechar atenção">Fechar</button></div><p class="muted">Convites para assumir atendimentos, retornos e pendências das suas conversas.</p><div id="conversationAttentionItems"></div></dialog><dialog id="followupDialog"><form id="followupForm"><div class="dialog-heading"><h2>Retomar conversa</h2><button type="button" data-dismiss="followupDialog" aria-label="Fechar lembrete">Fechar</button></div><p class="muted">O atendimento continua com você. Uma nova mensagem do paciente antecipa o retorno.</p><label>Data e hora (horário deste computador)<input id="conversationResumeAt" type="datetime-local" required></label><p id="followupError" class="workflow-error" role="alert" hidden></p><div class="dialog-actions"><button type="button" data-dismiss="followupDialog">Cancelar</button><button type="submit" class="primary">Salvar lembrete</button></div></form></dialog><dialog id="rejectTransferDialog"><form id="rejectTransferForm"><div class="dialog-heading"><h2>Recusar transferência</h2><button type="button" data-dismiss="rejectTransferDialog" aria-label="Fechar recusa">Fechar</button></div><label>Motivo<textarea id="transferRejectReason" required minlength="3" maxlength="500" rows="3" placeholder="Explique por que não poderá assumir agora"></textarea></label><p id="rejectTransferError" class="workflow-error" role="alert" hidden></p><div class="dialog-actions"><button type="button" data-dismiss="rejectTransferDialog">Voltar</button><button type="submit" class="primary">Confirmar recusa</button></div></form></dialog>`);
 document.querySelector('.header-tools').insertAdjacentHTML('afterbegin','<button type="button" id="conversationAttentionButton" class="small-button attention-button">Minha atenção <b id="conversationAttentionCount">0</b></button>');
 const detail=$('detailView');
 detail.querySelector('.conversation-context').insertAdjacentHTML('afterend','<div class="conversation-followup-bar"><label>Acompanhamento <select id="conversationFollowup"></select></label><button type="button" id="conversationReminder" class="small-button">Lembrar de retomar</button><span id="conversationReminderText"></span><span id="conversationViewers" aria-live="polite"></span></div><div id="pendingConversationTransfer" class="pending-conversation-transfer" hidden></div>');
 $('historySearchBar').insertAdjacentHTML('beforebegin','<div class="conversation-history-tools"><label>Histórico <select id="conversationHistoryKind"><option value="all">Tudo</option><option value="messages">Mensagens</option><option value="attachments">Anexos</option><option value="notes">Notas internas</option></select></label><span>Notas são visíveis somente para a equipe</span></div><details id="pinnedConversationNotes" class="pinned-conversation-notes" hidden><summary id="pinnedConversationSummary">Notas fixadas</summary><div id="pinnedConversationItems"></div></details>');
 $('conversationFollowup').innerHTML=Object.entries(labels).map(([value,label])=>`<option value="${value}">${label}</option>`).join('');
 let shownId=null,reminderContext=null,rejectId=null;
 function button(id,action,text){return `<button type="button" data-transfer-decision="${action}" data-transfer-id="${esc(id)}" class="small-button">${text}</button>`;}
 function renderAttention(){
  const count=attention.transfers.length+attention.items.length;
  $('conversationAttentionCount').textContent=count;
  $('conversationAttentionButton').classList.toggle('has-attention',count>0);
  const kinds={reminder:'Retorno vencido',reply:'Precisa de resposta',delivery:'Falha ou envio não confirmado'};
  html('conversationAttentionItems',attention.transfers.map(t=>`<article class="attention-item"><strong>Transferência recebida · ${esc(t.name)}</strong><p>${esc(agent(t.from))} → você · ${esc(t.queue)} · ${esc(date(t.at))}</p><p>${t.context?esc(t.context):'Sem contexto adicional. O histórico acompanhará a conversa após o aceite.'}</p><div>${button(t.id,'accept','Aceitar e atender')}${button(t.id,'reject','Recusar')}</div></article>`).join('')+attention.items.map(i=>`<article class="attention-item"><strong>${esc(kinds[i.kind])} · ${esc(i.name)}</strong><p>${i.at?esc(date(i.at)):''}</p><button type="button" class="small-button" data-attention-open="${esc(i.conversationId)}">Abrir conversa</button></article>`).join('')||(count?'':'<p class="attention-empty">Tudo em dia. Nenhuma pendência para você agora.</p>'));
 }
 async function load(){
  if(!session()?.agentId||attentionBusy)return;
  const owner=session();attentionBusy=true;
  try{const next=await api('conversation-attention');if(owner===session()){attention=next;attentionOwner=owner;renderAttention();}}
  finally{attentionBusy=false;}
 }
 async function pulse(force=false){
  if(!session()?.agentId||viewBusy)return;
  const c=current(),id=ctx.page()==='inbox'&&!document.hidden?c?.id||null:null;
  if(!force&&id===lastView&&Date.now()-lastBeat<15000)return;
  const owner=session(),generation=epoch;viewBusy=true;
  try{const viewers=await api('conversation-view',{tabId,conversationId:id});if(owner===session()&&generation===epoch){lastView=id;lastBeat=Date.now();if(current()?.id===id)$('conversationViewers').textContent=viewers.length?'Visualizando também: '+viewers.map(v=>v.name).join(', '):'';}}
  catch{if(owner===session())$('conversationViewers').textContent='';}
  finally{viewBusy=false;const nowId=ctx.page()==='inbox'&&!document.hidden?current()?.id||null:null;if(owner===session()&&generation===epoch&&nowId!==id)void pulse();}
 }
 function render(){
  const c=current();if(!c)return;
  if(shownId!==c.id){shownId=c.id;$('conversationHistoryKind').value='all';$('conversationViewers').textContent='';$('pinnedConversationNotes').open=false;}
  if(attentionOwner!==session()){attention={transfers:[],items:[]};renderAttention();}
  $('conversationFollowup').value=c.followupState||'needs-reply';$('conversationFollowup').disabled=!own(c);
  $('conversationReminder').disabled=!own(c);
  $('conversationReminderText').textContent=c.resumeAt?followupLabel(c)+' · '+date(c.resumeAt):'';
  const pending=c.transfers?.find(t=>t.status==='pending');
  $('pendingConversationTransfer').hidden=!pending;
  html('pendingConversationTransfer',pending?`<div><strong>Aguardando aceite de ${esc(agent(pending.to))}</strong><span>${esc(agent(pending.from))} continua responsável até o aceite.</span></div>${pending.from===session().agentId||pending.requestedBy===session().agentId?button(pending.id,'cancel','Cancelar pedido'):''}${pending.to===session().agentId?button(pending.id,'accept','Aceitar')+button(pending.id,'reject','Recusar'):''}`:'');
  const pinned=(c.notes||[]).filter(n=>c.pinnedNoteIds?.includes(n.id));
  $('pinnedConversationNotes').hidden=!pinned.length;$('pinnedConversationSummary').textContent=`Notas fixadas (${pinned.length})`;
  html('pinnedConversationItems',pinned.map(n=>`<article><small>${esc(agent(n.agentId))} · ${esc(date(n.at))}</small><p>${esc(n.text)}</p>${own(c)?`<button type="button" class="text-button" data-pin-note="${esc(n.id)}">Desafixar nota</button>`:''}</article>`).join(''));
  void pulse();
 }
 function pinButton(note,c){return own(c)?`<button type="button" class="quote-action" data-pin-note="${esc(note.id)}">${c.pinnedNoteIds?.includes(note.id)?'Desafixar nota':'Fixar nota'}</button>`:'';}
 function openReminder(){
  const c=current();if(!own(c))return;reminderContext={id:c.id,version:c.version};
  const at=c.resumeAt&&Date.parse(c.resumeAt)>Date.now()?new Date(c.resumeAt):new Date(Date.now()+3600000);
  at.setMinutes(at.getMinutes()-at.getTimezoneOffset());$('conversationResumeAt').value=at.toISOString().slice(0,16);
  $('followupError').hidden=true;$('followupDialog').showModal();
 }
 $('conversationAttentionButton').addEventListener('click',()=>run(async()=>{await load();$('conversationAttentionDialog').showModal();}));
 $('conversationReminder').addEventListener('click',openReminder);
 $('conversationHistoryKind').addEventListener('change',renderDetail);
 $('conversationFollowup').addEventListener('change',()=>{
  const c=current(),state=$('conversationFollowup').value;
  if(state==='later'){openReminder();$('conversationFollowup').value=c.followupState;return;}
  run(async()=>{await api('conversations/'+c.id+'/followup',{version:c.version,state});await refresh();toast('Acompanhamento atualizado.');});
 });
 $('followupForm').addEventListener('submit',e=>{e.preventDefault();run(async()=>{try{const at=new Date($('conversationResumeAt').value);if(!Number.isFinite(at.getTime()))throw Error('Escolha uma data e hora válidas.');await api('conversations/'+reminderContext.id+'/followup',{version:reminderContext.version,state:'later',resumeAt:at.toISOString()});$('followupDialog').close();await refresh();toast('Lembrete salvo. O retorno aparecerá em Minha atenção.');}catch(err){$('followupError').textContent=err.message;$('followupError').hidden=false;}});});
 async function decide(id,action,reason){const result=await api('transfers/'+id+'/'+action,{reason});await refresh();if(action==='accept'){if($('conversationAttentionDialog').open)$('conversationAttentionDialog').close();await open(result.conversationId);}toast(action==='accept'?'Transferência aceita. Você assumiu o atendimento.':action==='reject'?'Transferência recusada. O atendimento segue com o responsável atual.':'Pedido de transferência cancelado.');}
 $('rejectTransferForm').addEventListener('submit',e=>{e.preventDefault();run(async()=>{try{await decide(rejectId,'reject',$('transferRejectReason').value);$('rejectTransferDialog').close();}catch(err){$('rejectTransferError').textContent=err.message;$('rejectTransferError').hidden=false;}});});
 document.addEventListener('click',e=>{
  const b=e.target.closest('button');if(!b)return;
  if(b.dataset.attentionOpen){run(async()=>{$('conversationAttentionDialog').close();await open(b.dataset.attentionOpen);});}
  if(b.dataset.transferDecision){const id=b.dataset.transferId,action=b.dataset.transferDecision;if(action==='reject'){rejectId=id;$('transferRejectReason').value='';$('rejectTransferError').hidden=true;$('rejectTransferDialog').showModal();}else run(()=>decide(id,action));}
  if(b.dataset.pinNote){const c=current();run(async()=>{await api('conversations/'+c.id+'/pin-note',{version:c.version,noteId:b.dataset.pinNote,pinned:!c.pinnedNoteIds?.includes(b.dataset.pinNote)});await refresh();});}
 });
 document.addEventListener('visibilitychange',()=>void pulse(true));
 setInterval(()=>{void pulse();if($('conversationAttentionDialog').open&&!ctx.busy())void load().catch(()=>{});},15000);
 function reset(){epoch++;lastView=null;lastBeat=0;shownId=null;attentionOwner=null;attention={transfers:[],items:[]};reminderContext=null;rejectId=null;renderAttention();$('conversationViewers').textContent='';for(const id of ['conversationAttentionDialog','followupDialog','rejectTransferDialog'])if($(id).open)$(id).close();}
 return {render,load,pulse,reset,pinButton,historyMatches:m=>historyMatches(m,$('conversationHistoryKind').value),badge:c=>c.closed?'':`<span class="followup-badge">${esc(followupLabel(c))}</span>`};
}
const exported={mount,historyMatches,followupLabel};if(typeof module!=='undefined'&&module.exports)module.exports=exported;else root.SemDorConversationWorkflow=exported;
})(globalThis);
