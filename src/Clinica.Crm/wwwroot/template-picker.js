/* Shared catalog rules: the provider remains the source of approval and message content. */
(function(root){
  'use strict';
  const key=t=>t.name+'|'+t.language;
  function merge(drafts,provider,verified){
    const registered=new Map(provider.map(t=>[key(t),t]));
    const known=new Set(drafts.map(key));
    return [...drafts.map(d=>make(d,registered.get(key(d)),verified)),...provider.filter(p=>!known.has(key(p))).map(p=>make(null,p,verified))];
  }
  function make(d,p,verified){
    const source=p||d,approved=verified&&p?.status==='APPROVED';
    const automatic=d?.automation==='reminder';
    const sendable=!!(approved&&p.supported&&!p.buttons?.length&&!automatic);
    const text=p?p.text:d.body,count=p?p.parameters:d.parameters.length;
    // Descriptive fields are safe only when the registered body matches the clinic draft.
    const matched=!!(d&&(!p||d.body===p.text)&&d.parameters.length===count);
    let status='Aprovação não consultada',reason='Consulte a Infobip para verificar a disponibilidade neste número.';
    if(verified&&!p){status='Cadastro pendente';reason='Este modelo está preparado na biblioteca da clínica. Falta cadastrá-lo e obter a aprovação na Infobip para este número.';}
    else if(verified&&p){
      status=({APPROVED:'Aprovado',PENDING:'Em análise',REJECTED:'Rejeitado',PAUSED:'Pausado',DISABLED:'Desativado'})[p.status]||'Indisponível';
      reason=p.reason||'Este modelo ainda não está disponível para envio.';
      if(sendable){status='Pronto para enviar';reason='Confira as informações e a prévia antes de enviar.';}
      else if(approved&&automatic){status='Envio pela agenda';reason='A agenda preenche os dados e vincula a resposta à consulta. Use Agenda e confirmações para enviar este lembrete.';}
      else if(approved&&p.buttons?.length){status='Envio pela automação';reason='Este modelo tem botões vinculados à automação. O envio manual ainda não está disponível.';}
    }
    return {id:key(source),name:source.name,language:source.language,title:d?.title||source.name.replace(/_/g,' ').replace(/^./,s=>s.toUpperCase()),
      purpose:d?.purpose||'Modelo fornecido pela Infobip. Confira o idioma e o conteúdo antes de usar.',source:d?'clinic':'provider',
      text,parameters:count,labels:Array.from({length:count},(_,i)=>matched?d.parameters[i]:'Informação '+(i+1)),
      examples:matched?d.examples||[]:[],buttons:p?p.buttons||[]:d.buttons||[],category:p?.category||d?.category||'',
      status,reason,sendable,registered:!!p,automatic};
  }
  function valid(t,values){return !!t?.sendable&&values.length===t.parameters&&values.every(v=>typeof v==='string'&&v.trim().length>0&&v.length<=500&&!/[\r\n]/.test(v));}
  const api={merge,valid};
  if(typeof module!=='undefined'&&module.exports)module.exports=api;
  else root.TemplatePicker=api;
})(typeof globalThis!=='undefined'?globalThis:this);
