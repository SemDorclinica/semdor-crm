'use strict';
// As filas de acesso e distribuição no diálogo "Editar perfil e folgas" (Equipe). Um lugar só para montar as
// caixas de marcar e para ler o que foi marcado: assim a fila Retenção (PR #50) aparece e salva como as outras.
((root,factory)=>{if(typeof module==='object'&&module.exports)module.exports=factory();else root.TeamQueues=factory();})(typeof globalThis!=='undefined'?globalThis:this,()=>{
 const escape=v=>String(v??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
 // Uma caixa por fila que o servidor declara (session.queues); marcada se a pessoa já a tem.
 function render(queues,selected,esc=escape){const tem=new Set(selected||[]);return (queues||[]).map(q=>`<label class="inline-label team-queue"><input type="checkbox" name="teamQueue" value="${esc(q)}" ${tem.has(q)?'checked':''}><span>${esc(q)}</span></label>`).join('');}
 // O que vai no salvar: só as filas marcadas, na ordem da tela.
 function selected(container){return [...container.querySelectorAll('input:checked')].map(x=>x.value);}
 return {render,selected};
});
