/* Modelos do WhatsApp (out/2026): o CRM mostra SÓ os modelos aprovados pela Meta neste número.
   Não há biblioteca de rascunhos: o texto e a aprovação vêm da Meta. Aqui ficam apenas o nome em
   português, para que serve e o nome de cada campo dos modelos que a clínica cadastrou. */
(function(root){
  'use strict';
  const key=t=>t.name+'|'+t.language;
  // Botões que só a agenda pode enviar: a resposta precisa ficar ligada ao horário.
  const AGENDA=['confirmar','remarcar','cancelar'];
  const KNOWN={
    semdor_iniciar_atendimento:{title:'Iniciar atendimento',group:'Começar conversa',purpose:'Abre a conversa sobre um assunto. O paciente toca em "Continuar atendimento" e a janela abre.',labels:['Primeiro nome','Assunto (ex.: acupuntura)']},
    semdor_retorno_contato:{title:'Retornar o contato',group:'Começar conversa',purpose:'Para responder quem ligou, mandou mensagem fora do horário ou pediu retorno.',labels:['Primeiro nome']},
    semdor_retomar_conversa:{title:'Retomar a conversa',group:'Começar conversa',purpose:'Retoma um atendimento que parou, dizendo o assunto.',labels:['Primeiro nome','Assunto (ex.: o seu agendamento)']},
    semdor_horario_remarcado:{title:'Horário remarcado',group:'Agenda',purpose:'Avisa o novo dia e horário depois de remarcar na agenda.',labels:['Primeiro nome','Novo dia e horário']},
    semdor_falta_reagendar:{title:'Faltou: reagendar',group:'Agenda',purpose:'Para o paciente que não veio. Ele toca em "Quero reagendar".',labels:['Primeiro nome','Dia e horário que perdeu']},
    semdor_vaga_disponivel:{title:'Vaga disponível',group:'Agenda',purpose:'Oferece um horário que abriu para quem pediu encaixe.',labels:['Primeiro nome','Dia e horário livre']},
    semdor_agendamento_confirmado:{title:'Agendamento marcado',group:'Agenda',purpose:'Confirma a data e a hora de um horário marcado.',labels:['Primeiro nome','Dia e horário']},
    semdor_informacao_pendente:{title:'Falta uma informação',group:'Atendimento',purpose:'Pede um documento ou dado para continuar (pedido médico, carteirinha...).',labels:['Primeiro nome','O que falta (ex.: foto do pedido médico)']},
    semdor_orcamento:{title:'Orçamento',group:'Atendimento',purpose:'Envia o valor pedido pelo paciente.',labels:['Primeiro nome','Orçamento (ex.: sessão de acupuntura R$ 150,00)']},
    semdor_documento:{title:'Documento',group:'Atendimento',purpose:'Envia um documento ao paciente.',labels:['Primeiro nome']},
    semdor_lembrete_sessao:{title:'Confirmação do dia',group:'Automático',purpose:'Sai sozinho no dia da sessão, pela agenda.',labels:['Primeiro nome','Dia e horário']},
    semdor_recall:{title:'Convite de retorno',group:'Recall',purpose:'Convite para quem está sem voltar. Sai pela tela Recall.',labels:['Primeiro nome']}
  };
  function agendaButtons(t){return (t.buttons||[]).some(b=>AGENDA.includes(String(b).toLowerCase()));}
  function make(p){
    const known=KNOWN[p.name],automatic=p.name==='semdor_lembrete_sessao'||agendaButtons(p);
    const approved=p.status==='APPROVED',sendable=!!(approved&&p.supported&&!automatic);
    let status='Pronto para enviar',reason='Confira as informações e a prévia antes de enviar.';
    if(!approved){status='Indisponível';reason='Este modelo não está aprovado pela Meta.';}
    else if(!p.supported){status='Indisponível';reason=p.reason||'O CRM ainda não envia este formato de modelo.';}
    else if(automatic){status='Envio pela agenda';reason='A agenda preenche os dados e liga a resposta ao horário. Ele sai sozinho.';}
    return {id:key(p),name:p.name,language:p.language,title:known?.title||p.name.replace(/^semdor_/,'').replace(/_/g,' ').replace(/^./,s=>s.toUpperCase()),
      group:known?.group||'Outros',purpose:known?.purpose||'Modelo aprovado pela Meta. Confira o texto antes de usar.',source:'provider',
      text:p.text,parameters:p.parameters,labels:Array.from({length:p.parameters},(_,i)=>known?.labels?.[i]||'Informação '+(i+1)),
      examples:[],buttons:p.buttons||[],category:p.category||'',status,reason,sendable,registered:true,automatic};
  }
  // Só aprovados entram na lista; os que a agenda envia sozinha ficam por último.
  function catalog(provider){return (provider||[]).filter(p=>p.status==='APPROVED').map(make).sort((a,b)=>Number(a.automatic)-Number(b.automatic)||a.title.localeCompare(b.title,'pt-BR'));}
  function valid(t,values){return !!t?.sendable&&values.length===t.parameters&&values.every(v=>typeof v==='string'&&v.trim().length>0&&v.length<=500&&!/[\r\n]/.test(v));}
  const api={catalog,valid,KNOWN};
  if(typeof module!=='undefined'&&module.exports)module.exports=api;
  else root.TemplatePicker=api;
})(typeof globalThis!=='undefined'?globalThis:this);
