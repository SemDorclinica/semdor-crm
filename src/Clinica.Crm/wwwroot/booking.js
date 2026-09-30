'use strict';
(() => {
function mount({current:getCurrent, $, esc, api, own, options, html, clinicTime, run, submit, toast, refresh}) {
// Human scheduling, independent of AI. All writes use durable server-issued offer IDs.
let bookingContext = null;
document.body.insertAdjacentHTML('beforeend', `<aside id="bookingPanel" class="booking-panel" aria-labelledby="bookingTitle" hidden>
 <header class="booking-heading"><div><small>AGENDA DO CLÍNICO</small><h2 id="bookingTitle">Agendar nesta conversa</h2></div><button id="bookingClose" type="button" aria-label="Voltar à conversa">×</button></header>
 <p id="bookingStatus" role="status">Consultando a integração…</p>
 <div id="bookingContent" hidden>
 <form id="bookingSearchForm"><fieldset id="bookingFields">
 <label>Paciente deste telefone<select id="bookingPatient" required></select></label><p id="bookingPatientHint" class="muted"></p>
 <div class="booking-fields"><label>Atendimento<select id="bookingService" required></select></label><label id="bookingSpecialtyLabel">Especialidade<select id="bookingSpecialty"></select></label>
 <label>Profissional<select id="bookingProfessional" required></select></label><label>Sala<select id="bookingRoom"></select></label></div>
 <p id="bookingSchedule" class="muted"></p>
 <div class="booking-fields"><label>Buscar de<input id="bookingFrom" type="date" required></label><label>Até<input id="bookingThrough" type="date" required></label>
 <label>A partir das<input id="bookingAfter" type="time" value="07:00" required></label><label>Terminando até<input id="bookingBefore" type="time" value="20:00" required></label>
 <label>Duração em minutos<input id="bookingDuration" type="number" value="30" min="5" max="240" required></label></div>
 <div class="booking-presets"><button type="button" data-booking-period="morning">Manhã</button><button type="button" data-booking-period="afternoon">Tarde</button><button type="button" data-booking-period="evening">Após 17h</button></div>
 <fieldset class="booking-weekdays"><legend>Dias que o paciente pode vir</legend>${['Dom','Seg','Ter','Qua','Qui','Sex','Sáb'].map((d,i)=>`<label><input type="checkbox" name="bookingWeekday" value="${i}" ${i?'checked':''}>${d}</label>`).join('')}</fieldset>
 <button class="primary" type="submit">Buscar horários disponíveis</button>
 </fieldset></form>
 <section aria-label="Vagas encontradas"><p id="bookingCriterion" class="muted"></p><div id="bookingSlots" class="booking-slots"></div></section>
 <section class="booking-reservations"><h3>Reservas e agendamentos desta conversa</h3><div id="bookingHistory"></div></section>
 <section class="booking-calendar-section"><div class="booking-calendar-heading"><h3>Calendário</h3><select id="bookingCalendarDays" aria-label="Período do calendário"><option value="1">Dia</option><option value="7" selected>Semana</option></select><button id="bookingCalendarRefresh" type="button">Atualizar</button></div>
 <p class="muted">A partir da data escolhida, filtrado por profissional e sala. Horários de Brasília. Espaços em branco não garantem disponibilidade: use a busca.</p>
 <p id="bookingCalendarStatus" role="status"></p><div id="bookingCalendar" class="booking-calendar"></div></section>
 </div></aside>`);

function bookingValid(context = bookingContext) { return context && context === bookingContext && getCurrent()?.id === context.id && own(getCurrent()) && !getCurrent().closed; }
function bookingPath(context, suffix='') { return 'conversations/'+encodeURIComponent(context.id)+'/booking'+suffix; }
function bookingDate(add=0) { const d=new Date(Date.now()-3*3600000); d.setUTCDate(d.getUTCDate()+add); return d.toISOString().slice(0,10); }
function bookingResetSearch() { if(bookingContext)bookingContext.offer=null;html('bookingSlots','');$('bookingCriterion').textContent=''; }
function bookingBusy(busy) { $('bookingFields').disabled=busy;document.querySelectorAll('#bookingHistory button, #bookingSlots button').forEach(b=>b.disabled=busy); }
function bookingProfessionals() {
 const d=bookingContext?.catalog;if(!d)return;
 const service=d.services.find(s=>s.code===$('bookingService').value); const specialty=service?.requiresSpecialty?$('bookingSpecialty').value:null;
 const previous=$('bookingProfessional').value;
 const eligible=d.professionals.filter(p=>(!p.qualifications||p.qualifications.some(q=>q.serviceCode===service?.code&&(q.specialtyCode||null)===(specialty||null)))
   && (p.specialtyCode!=='Psicologia'||service?.requiresSpecialty&&specialty==='Psicologia'));
 options('bookingProfessional',[['','Selecione quem vai atender'],...eligible.map(p=>[p.id,p.name])]);
 if(eligible.some(p=>String(p.id)===previous))$('bookingProfessional').value=previous;
 bookingProfessionalChanged();
}
function bookingProfessionalChanged() {
 const p=bookingContext?.catalog?.professionals.find(p=>p.id===Number($('bookingProfessional').value));
 $('bookingSchedule').textContent=p?.schedule||'Escolha um profissional para consultar sua jornada e suas vagas.';
 if(p)$('bookingDuration').value=p.duration;
 bookingResetSearch();
}
async function openBooking() {
 if(!getCurrent()||!own(getCurrent())||getCurrent().closed)throw Error('Assuma o atendimento humano para usar a agenda.');
 const context={id:getCurrent().id,catalog:null,items:[],offer:null,calendarRequest:0};bookingContext=context;
 $('bookingPanel').hidden=false;$('bookingContent').hidden=true;$('bookingStatus').textContent='Consultando a integração…';
 $('bookingTitle').textContent='Agendar · '+getCurrent().name;html('bookingHistory','');bookingResetSearch();
 const history=await api(bookingPath(context));if(!bookingValid(context))return;
 if(!history.enabled){$('bookingStatus').textContent='Novo agendamento ainda não habilitado nesta instalação. A agenda precisa estar conectada ao Clínico.';return;}
 const catalog=await api(bookingPath(context,'/catalog'));if(!bookingValid(context))return;
 context.catalog=catalog;context.items=history.items;
 options('bookingPatient',[['','Selecione o paciente'],...catalog.patients.map(p=>[p.id,p.name+' · #'+p.id])]);
 if(catalog.patients.length===1)$('bookingPatient').value=catalog.patients[0].id;
 $('bookingPatientHint').textContent=catalog.patients.length===0?'Nenhum paciente cadastrado com este telefone. Cadastre ou corrija o telefone no Clínico e reabra a agenda.':catalog.patients.length>1?'Telefone compartilhado: confirme o nome e selecione o paciente correto.':'Confirme com quem está falando antes de agendar.';
 options('bookingService',catalog.services.map(s=>[s.code,s.name]));options('bookingSpecialty',[['','Selecione a especialidade'],...catalog.specialties.map(s=>[s.code,s.name])]);
 options('bookingRoom',[['','Sem sala definida'],...catalog.rooms.map(s=>[s.id,s.name+' · capacidade '+s.capacity])]);
 $('bookingFrom').value=bookingDate();$('bookingThrough').value=bookingDate(7);$('bookingFrom').min=bookingDate();$('bookingThrough').max=bookingDate(60);
 $('bookingAfter').value='07:00';$('bookingBefore').value='20:00';
 $('bookingStatus').textContent='1. Busque vagas · 2. Reserve por 5 minutos · 3. Confirme o horário combinado.';
 $('bookingContent').hidden=false;bookingServiceChanged();renderBookingHistory();await refreshBookingCalendar();
}
function bookingServiceChanged() {
 const required=bookingContext?.catalog.services.find(s=>s.code===$('bookingService').value)?.requiresSpecialty;
 $('bookingSpecialtyLabel').hidden=!required;$('bookingSpecialty').required=!!required;
 if(!required)$('bookingSpecialty').value='';bookingProfessionals();
}
function bookingQuery() {
 return {phone:'',patientId:Number($('bookingPatient').value),professionalId:Number($('bookingProfessional').value),roomId:Number($('bookingRoom').value)||null,
 serviceCode:$('bookingService').value,specialtyCode:$('bookingSpecialty').value||null,duration:Number($('bookingDuration').value),
 from:$('bookingFrom').value,through:$('bookingThrough').value,after:$('bookingAfter').value+':00',before:$('bookingBefore').value+':00',
 weekdays:[...document.querySelectorAll('[name=bookingWeekday]:checked')].map(x=>Number(x.value))};
}
async function refreshBookingCalendar() {
 const context=bookingContext;if(!bookingValid(context)||!context.catalog)return;
 const request=++context.calendarRequest;
 $('bookingCalendarStatus').textContent='Atualizando horários…';
 try {
  const from=$('bookingFrom').value,days=Number($('bookingCalendarDays').value);
  const d=await api(bookingPath(context,'/calendar'),{phone:'',from,days,professionalId:Number($('bookingProfessional').value)||null,roomId:Number($('bookingRoom').value)||null});
  if(!bookingValid(context)||context.calendarRequest!==request)return;
  $('bookingCalendarStatus').textContent='Consultado às '+new Date(d.readAt).toLocaleTimeString('pt-BR')+' · Atualização a cada 30 segundos enquanto aberto.';
  html('bookingCalendar',Array.from({length:days},(_,i)=>{const day=new Date(from+'T12:00:00-03:00');day.setUTCDate(day.getUTCDate()+i);const key=day.toISOString().slice(0,10);
   const rows=d.items.filter(x=>new Date(x.startsAt).getTime()<new Date(key+'T23:59:59-03:00').getTime()&&new Date(x.endsAt)>new Date(key+'T00:00:00-03:00'));
   return `<section class="booking-day"><h4>${esc(day.toLocaleDateString('pt-BR',{timeZone:'America/Sao_Paulo',weekday:'short',day:'2-digit',month:'2-digit'}))}</h4>${rows.map(x=>`<article class="booking-event ${x.state==='held'?'booking-held':x.state==='blocked'?'booking-blocked':''}"><strong>${esc(new Date(x.startsAt).toLocaleTimeString('pt-BR',{timeZone:'America/Sao_Paulo',hour:'2-digit',minute:'2-digit'}))}–${esc(new Date(x.endsAt).toLocaleTimeString('pt-BR',{timeZone:'America/Sao_Paulo',hour:'2-digit',minute:'2-digit'}))}</strong><span>${x.state==='held'?'Reserva temporária':x.state==='blocked'?'Bloqueado':x.thisContact?'Consulta deste contato':'Ocupado'}</span><small>${esc(context.catalog.professionals.find(p=>p.id===x.professionalId)?.name||'Todos os profissionais')}${x.roomId?' · '+esc(context.catalog.rooms.find(s=>s.id===x.roomId)?.name||'Sala'):''}</small></article>`).join('')||'<p class="muted">Sem ocupações registradas.</p>'}</section>`;
  }).join(''));
 } catch(e) {if(bookingValid(context)&&context.calendarRequest===request)$('bookingCalendarStatus').textContent='Não foi possível atualizar. Os horários exibidos podem estar antigos. '+e.message;}
}
function renderBookingHistory() {
 const context=bookingContext;if(!context?.catalog)return;
 const label={held:'Reserva temporária',booked:'Agendamento confirmado',released:'Reserva liberada',expired:'Reserva expirada',conflict:'Pedido recusado',uncertain:'Resultado pendente',confirming:'Confirmação pendente',reserving:'Reserva pendente',releasing:'Liberação pendente'};
 html('bookingHistory',context.items.map(x=>{
  const r=x.reservation,expired=r?.state==='held'&&new Date(r.expiresAt)<=new Date(),held=x.state==='held'&&!expired;
  const patient=context.catalog.patients.find(p=>p.id===x.patientId)?.name||'Paciente #'+x.patientId;
  const professional=context.catalog.professionals.find(p=>p.id===x.professionalId)?.name||'Profissional';
  return `<article class="booking-reservation"><strong>${esc(label[expired?'expired':x.state]||'Confira o resultado')}</strong><p>${esc(patient)} · ${esc(professional)}<br>${esc(clinicTime(r?.startsAt||x.selected))} · ${x.duration} min</p>
   ${held?`<p class="booking-countdown" data-booking-expiry="${esc(r.expiresAt)}"></p><label class="booking-confirm-check"><input type="checkbox" data-booking-confirm="${esc(x.id)}">Confirmei o paciente e combinei este horário.</label><button class="primary" data-booking-action="confirm" data-booking-id="${esc(x.id)}">Confirmar no Clínico</button> <button data-booking-action="release" data-booking-id="${esc(x.id)}">Liberar vaga</button>`:''}
   ${r?.receipt?`<p>Agendamento #${r.receipt.appointmentId} registrado. A confirmação por mensagem pode ser enviada na conversa.</p>`:!['released','expired'].includes(x.state)?`<button class="text-button" data-booking-action="status" data-booking-id="${esc(x.id)}">Conferir resultado</button>`:''}
  </article>`;
 }).join('')||'<p class="muted">As reservas feitas aqui aparecerão neste histórico.</p>');
 bookingTick();
}
function bookingTick() {
 document.querySelectorAll('[data-booking-expiry]').forEach(el=>{const seconds=Math.max(0,Math.ceil((new Date(el.dataset.bookingExpiry)-Date.now())/1000));
 el.textContent=seconds?'Vaga reservada por mais '+Math.floor(seconds/60)+'min '+String(seconds%60).padStart(2,'0')+'s.':'Reserva expirada. Consulte novas vagas.';
 if(!seconds){const article=el.closest('article');article.querySelector('[data-booking-action=confirm]').disabled=true;}});
 if(bookingContext&&!bookingValid()){$('bookingPanel').hidden=true;bookingContext=null;}
}
async function reloadBookingHistory(context) {const d=await api(bookingPath(context));if(!bookingValid(context))return;context.items=d.items;renderBookingHistory();}
async function bookingRun(action) {
 const context=bookingContext;if(!bookingValid(context))throw Error('O atendimento mudou. Reabra a agenda.');
 bookingBusy(true);
 try {await action(context);} catch(e){if(bookingValid(context))$('bookingStatus').textContent=e.message;throw e;}
 finally {if(bookingValid(context)){try{await reloadBookingHistory(context);}finally{bookingBusy(false);bookingTick();}}}
}
submit('bookingSearchForm',()=>bookingRun(async context=>{
 bookingResetSearch();const query=bookingQuery();if(!query.weekdays.length)throw Error('Selecione pelo menos um dia da semana.');
 const latest=await api('conversations/'+encodeURIComponent(context.id));if(!bookingValid(context))return;
 const offer=await api(bookingPath(context,'/slots'),{version:latest.version,query});if(!bookingValid(context))return;
 context.offer=offer;$('bookingCriterion').textContent=offer.slots.criterion+(offer.slots.assumedSchedule?' Jornada presumida: confira o cadastro do profissional.':'');
 html('bookingSlots',offer.slots.slots.map((t,i)=>`<button type="button" data-booking-slot="${i}">${esc(clinicTime(t))}<small>Reservar por 5 minutos</small></button>`).join('')||'<p>Nenhuma vaga encontrada. Amplie o período ou escolha outro profissional.</p>');
 $('bookingStatus').textContent='Vagas consultadas agora. Selecione uma para reservar enquanto combina com o paciente.';await refreshBookingCalendar();
}));
$('bookingSlots').addEventListener('click',e=>{const b=e.target.closest('[data-booking-slot]');if(!b)return;const context=bookingContext,offer=context?.offer;if(!offer)return;
 run(()=>bookingRun(async c=>{await api(bookingPath(c,'/hold'),{offerId:offer.id,startsAt:offer.slots.slots[Number(b.dataset.bookingSlot)]});if(!bookingValid(c))return;bookingResetSearch();$('bookingStatus').textContent='Reserva registrada. Combine o horário e confirme abaixo antes de o prazo terminar.';await refreshBookingCalendar();}));
});
$('bookingHistory').addEventListener('click',e=>{const b=e.target.closest('[data-booking-action]');if(!b)return;
 const operation=b.dataset.bookingAction,id=b.dataset.bookingId;
 const checked=document.querySelector('[data-booking-confirm="'+id+'"]')?.checked||false;
 if(operation==='confirm'&&!checked){toast('Confirme o paciente e o horário combinado.');return;}
 run(()=>bookingRun(async c=>{const result=await api(bookingPath(c,'/'+operation),{offerId:id,patientConfirmed:checked});if(!bookingValid(c))return;
 $('bookingStatus').textContent=result.reservation?.receipt?'Agendamento confirmado no Clínico. Nenhuma mensagem enviada automaticamente.':'Resultado atualizado. Confira a reserva abaixo.';
 await refreshBookingCalendar();await refresh();}));
});
$('bookingFields').addEventListener('change',()=>bookingResetSearch());
$('bookingService').addEventListener('change',bookingServiceChanged);$('bookingSpecialty').addEventListener('change',bookingProfessionals);
$('bookingProfessional').addEventListener('change',()=>{bookingProfessionalChanged();run(refreshBookingCalendar);});
$('bookingRoom').addEventListener('change',()=>run(refreshBookingCalendar));$('bookingFrom').addEventListener('change',()=>run(refreshBookingCalendar));
$('bookingCalendarDays').addEventListener('change',()=>run(refreshBookingCalendar));$('bookingCalendarRefresh').addEventListener('click',()=>run(refreshBookingCalendar));
$('bookingClose').addEventListener('click',()=>{$('bookingPanel').hidden=true;bookingContext=null;});
document.addEventListener('click',e=>{if(e.target.closest('[data-open-booking]'))run(async()=>{try{await openBooking();}catch(error){if(bookingValid())$('bookingStatus').textContent=error.message;throw error;}});
 const period=e.target.closest('[data-booking-period]')?.dataset.bookingPeriod;if(period){const times={morning:['07:00','12:00'],afternoon:['12:00','20:00'],evening:['17:00','20:00']}[period];$('bookingAfter').value=times[0];$('bookingBefore').value=times[1];bookingResetSearch();}});
setInterval(bookingTick,1000);setInterval(()=>{if(bookingValid()&&!$('bookingPanel').hidden)run(refreshBookingCalendar);},30000);

}
globalThis.SemDorBooking={mount};
})();
