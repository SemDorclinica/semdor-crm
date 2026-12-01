const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs');
const vm=require('node:vm');
const tools=require('../src/Clinica.Crm/wwwroot/workspace-tools.js');

test('horários relativos respeitam os limites de minuto, hora e dia',()=>{
 const now=Date.parse('2026-09-30T15:00:00Z');
 const ago=seconds=>new Date(now-seconds*1000).toISOString();
 assert.equal(tools.relativeTime(ago(59),now),'Agora');
 assert.equal(tools.relativeTime(ago(60),now),'há 1 min');
 assert.equal(tools.relativeTime(ago(3599),now),'há 59 min');
 assert.equal(tools.relativeTime(ago(3600),now),'há 1 h');
 assert.equal(tools.relativeTime(ago(86400),now),'há 1 d');
 assert.equal(tools.relativeTime(ago(604800),now),'23/09');
 assert.equal(tools.relativeTime('inválido',now),'—');
});

test('etiquetas incluem contato e especialidade sem repetir grafias equivalentes',()=>{
 assert.deepEqual(tools.conversationLabels({receptionTopic:'Acupuntura'},{tags:['ACUPUNTURA','Retorno','retorno','']},'Acupuntura'),['Acupuntura','Retorno']);
 assert.deepEqual(tools.conversationLabels({},{}),[]);
 assert.equal(tools.labelTone('PSIQUIATRIA'),'plum');
 assert.equal(tools.labelTone('<script>alert(1)</script>'),'blue');
});

function row(conversation,contact={tags:[]}){
 const source=fs.readFileSync(require.resolve('../src/Clinica.Crm/wwwroot/app.js'),'utf8');
 const start=source.indexOf('function conversationRow(c){');
 const end=source.indexOf('async function open(',start);
 const context={WorkspaceTools:tools,SituacaoDaConversa:require('../src/Clinica.Crm/wwwroot/situacao-da-conversa.js'),current:null,data:{outcomes:{scheduled:'Consulta agendada'}},card:()=>contact,specialtyName:c=>c||'',name:c=>c.name,
  initials:()=>'<',agent:()=>'<operator>',date:()=>'',time:()=>'',icon:()=>'<svg></svg>',
  esc:v=>String(v??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c])),
  conversationWorkflow:{badge:()=>'<span>Retorno vencido</span>'}};
 vm.createContext(context);vm.runInContext(source.slice(start,end),context);
 return context.conversationRow({id:'id',name:'Nome',updatedAt:new Date().toISOString(),priority:'Normal',...conversation});
}
test('conteúdo do paciente é escapado e etiquetas excedentes continuam acessíveis',()=>{
 const markup=row({name:'<img src=x>',preview:'<script>alert(1)</script>',queue:'<fila>',unread:101},{tags:['<especialidade>','Retorno','Convênio']});
 assert.ok(markup.includes('&lt;img src=x&gt;'));
 assert.ok(markup.includes('&lt;script&gt;'));
 assert.ok(markup.includes('&lt;especialidade&gt;'));
 assert.ok(markup.includes('title="Convênio"'));
 assert.ok(markup.includes('101 mensagens não lidas'));
 assert.ok(markup.includes('99+'));
 assert.ok(!markup.includes('<script>'));
});
test('retorno vencido e espera em expediente permanecem visíveis na fila',()=>{
 const markup=row({followupState:'needs-reply',resumeAt:'2020-01-01T00:00:00Z',waitingSince:'2020-01-01T00:00:00Z',waitingBusinessSeconds:900});
 assert.ok(markup.includes('Retorno vencido'));
 assert.ok(markup.includes('Espera acima de 15 min em expediente'));
 assert.ok(!row({waitingSince:'2020-01-01T00:00:00Z',waitingBusinessSeconds:null}).includes('Espera acima'));
 // Dez/2026 (dono): só a falha definitiva acusa; o envio sem confirmação é relógio dentro da conversa.
 assert.ok(row({deliveryAttention:true}).includes('Mensagem não enviada'));
 assert.ok(row({inboxState:'resolved'}).includes('Resolvido'));
 assert.ok(row({inboxState:'window-closed'}).includes('Janela fechada'));
 // A IA saiu do produto: conversa que o servidor ainda marca como 'ai' aparece como aguardando a recepção.
 const urgentAi=row({attendanceMode:'ai',priority:'Urgente'});
 assert.ok(urgentAi.includes('Aguardando responsável')&&!urgentAi.includes('IA'));
 assert.ok(urgentAi.includes('Urgente'));
 assert.ok(!row({closed:true,resolution:{outcome:'scheduled'}}).includes('Consulta agendada')) // nov/2026: a lista não marca encerrada;
});
