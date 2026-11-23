'use strict';
// Equipe › Editar perfil e folgas: as filas aparecem e marcar Retenção vai no salvar (defeito de 18/11/2026).
const test=require('node:test'),assert=require('node:assert/strict'),vm=require('node:vm'),fs=require('node:fs'),path=require('node:path');
const TeamQueues=require('../src/Clinica.Crm/wwwroot/team-queues.js');
const raiz=path.join(__dirname,'../src/Clinica.Crm/wwwroot');
const html=fs.readFileSync(path.join(raiz,'index.html'),'utf8');
const app=fs.readFileSync(path.join(raiz,'app.js'),'utf8');
const filas=['Recepção','Agendamento','Financeiro','Retenção'];

// Um contêiner que entende o HTML que o render produz: caixas com value e checked, e marcar/desmarcar.
function container(markup){const caixas=[...markup.matchAll(/<input type="checkbox" name="teamQueue" value="([^"]*)" ?(checked)?>/g)].map(m=>({value:m[1].replace(/&amp;/g,'&'),checked:!!m[2]}));
 return {caixas,marcar:(v,s=true)=>{caixas.find(c=>c.value===v).checked=s;},querySelectorAll:sel=>{assert.equal(sel,'input:checked');return caixas.filter(c=>c.checked);}};}

test('o grupo de filas do diálogo não nasce escondido',()=>{
 const tag=html.match(/<fieldset[^>]*id="teamQueuesField"[^>]*>/);
 assert.ok(tag,'o fieldset das filas existe no diálogo da equipe');
 assert.doesNotMatch(tag[0],/\bhidden\b/);
 assert.match(html,/<legend>Filas de acesso e distribuição<\/legend><p class="muted">[^<]*<\/p><div id="teamQueues"><\/div><\/fieldset>/);
});

test('o módulo das filas carrega antes do app.js',()=>{
 const modulo=html.indexOf('/team-queues.js'),principal=html.indexOf('/app.js');
 assert.ok(modulo>0&&principal>modulo);
});

test('toda fila do servidor vira uma caixa, inclusive Retenção, marcada se a pessoa já a tem',()=>{
 const c=container(TeamQueues.render(filas,['Recepção']));
 assert.deepEqual(c.caixas.map(x=>x.value),filas);
 assert.deepEqual(c.caixas.filter(x=>x.checked).map(x=>x.value),['Recepção']);
});

test('texto da fila é escapado',()=>{
 assert.match(TeamQueues.render(['A<b>&"'],[]),/value="A&lt;b&gt;&amp;&quot;"/);
});

test('abrir o diálogo pelo app.js monta as filas pelo módulo',()=>{
 assert.match(app,/html\('teamQueues',TeamQueues\.render\(session\.queues,teamEdit\.queues,esc\)\)/);
});

test('marcar Retenção e salvar manda Retenção no corpo do /api/team',async()=>{
 const linha=app.slice(app.indexOf("submit('teamForm'"),app.indexOf('\n',app.indexOf("submit('teamForm'")));
 const caixas=container(TeamQueues.render(filas,['Recepção']));
 caixas.marcar('Retenção');
 const enviados=[],els={teamRole:{value:'attendant'},teamAvailable:{checked:true},teamCapacity:{value:'3'},teamDaysOff:{value:'2026-12-24\n2026-12-31'},teamQueues:caixas,teamDialog:{close(){}}};
 let salvar;const ctx={TeamQueues,teamEdit:{id:'bia',queues:['Recepção']},$:id=>els[id],submit:(id,fn)=>{assert.equal(id,'teamForm');salvar=fn;},api:async(rota,corpo)=>{enviados.push([rota,corpo]);},refresh:async()=>{},toast:()=>{}};
 vm.createContext(ctx);vm.runInContext(linha,ctx);
 await salvar();
 assert.equal(enviados.length,1);
 const [rota,corpo]=enviados[0];
 assert.equal(rota,'team');
 assert.deepEqual([...corpo.queues],['Recepção','Retenção']);
 assert.deepEqual([...corpo.daysOff],['2026-12-24','2026-12-31']);
 assert.equal(corpo.maxOpenConversations,3);
});

test('no celular as filas viram uma coluna com área de toque de 40 px',()=>{
 const css=fs.readFileSync(path.join(raiz,'design.css'),'utf8');
 assert.match(css,/#teamQueues \{ display: flex; flex-wrap: wrap;/);
 assert.match(css,/@media \(max-width: 760px\) \{ #teamQueues \{ flex-direction: column; gap: 0; \} #teamQueues \.team-queue \{ min-height: 40px; margin: 0; \} \}/);
});
