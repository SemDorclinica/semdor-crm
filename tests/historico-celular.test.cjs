'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const H=require('../src/Clinica.Crm/wwwroot/historico-celular.js');

const base={ligado:true,situacao:'Importando o histórico do celular.',cadastroConcluidoEm:'2026-11-23T12:00:00Z',prazoAte:'2026-11-24T12:00:00Z',prazoVencido:false,horasRestantes:20,
 contatosPedidosEm:null,historicoPedidoEm:'2026-11-23T12:30:00Z',fase:1,nomeDaFase:'Fase 2 de 3: até 90 dias',progresso:40,blocos:3,blocosNaFila:2,recebidas:120,importadas:100,puladas:20,
 repetidas:5,daEquipe:10,semTelefone:5,erros:0,celularRecusou:false,ultimaFalha:null,nomesAtualizados:4,midiasGuardadas:2,conversasNovas:30,atualizadoEm:'2026-11-23T13:00:00Z',completo:false};

test('o quadro mostra fase, blocos, importadas de um total, puladas (com as só-BSUID), erros e o prazo',()=>{
 const h=H.html(base);
 assert.match(h,/Fase 2 de 3: até 90 dias · 40%/);
 assert.match(h,/3 blocos importados · 2 na fila/);
 assert.match(h,/100 de 120/);
 assert.match(h,/5 repetidas · 10 da equipe · 5 só com BSUID/);
 assert.match(h,/Histórico pedido em/);
 assert.match(h,/class="metrics"/,'usa a grade responsiva comum (design.css)');
});
test('desligada (ou sem acesso da gestão) o quadro some inteiro',()=>{
 assert.equal(H.html({...base,ligado:false}),'');
 assert.equal(H.html(null),'');
});
test('prazo vencido sem pedido, recusa do celular e erro pedem atenção; o texto do erro é escapado',()=>{
 const vencido=H.html({...base,historicoPedidoEm:null,prazoVencido:true,horasRestantes:0});
 assert.match(vencido,/pill amber/);assert.match(vencido,/O prazo terminou/);
 assert.match(H.html({...base,historicoPedidoEm:null}),/Faltam cerca de 20 h/);
 const erro=H.html({...base,erros:1,ultimaFalha:'<b>Bloco</b> ilegível'});
 assert.match(erro,/&lt;b&gt;Bloco&lt;\/b&gt;/);assert.doesNotMatch(erro,/<b>Bloco/);
 assert.match(H.html({...base,completo:true}),/pill green/);
});
