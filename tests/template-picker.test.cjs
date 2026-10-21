'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const TemplatePicker=require('../src/Clinica.Crm/wwwroot/template-picker.js');
const meta=(name,extra={})=>({name,language:'pt_BR',status:'APPROVED',text:'Olá, {{1}}! Texto aprovado.',parameters:1,supported:true,reason:'',buttons:[],category:'UTILITY',...extra});

test('só modelos aprovados pela Meta entram no catálogo; não há rascunho da clínica',()=>{
 const list=TemplatePicker.catalog([meta('semdor_retorno_contato'),meta('semdor_saudacao',{status:'PENDING'}),meta('antigo',{status:'REJECTED'})]);
 assert.deepEqual(list.map(t=>t.name),['semdor_retorno_contato']);
 assert.equal(list[0].title,'Retornar o contato');assert.equal(list[0].group,'Começar conversa');assert.ok(list[0].sendable);
});
test('botão de resposta rápida pode ser enviado à mão; botões da agenda e o lembrete só pela automação',()=>{
 const [quick,agenda,lembrete]=['semdor_iniciar_atendimento','confirmacao','semdor_lembrete_sessao'].map(n=>TemplatePicker.catalog([meta(n,{buttons:n==='confirmacao'?['Confirmar','Remarcar','Cancelar']:n==='semdor_iniciar_atendimento'?['Continuar atendimento']:[]})])[0]);
 assert.ok(quick.sendable);assert.equal(agenda.sendable,false);assert.equal(agenda.status,'Envio pela agenda');assert.equal(lembrete.sendable,false);
});
test('campos com nome em português para os modelos da clínica e neutros para os demais',()=>{
 const list=TemplatePicker.catalog([meta('semdor_horario_remarcado',{parameters:2}),meta('outro_modelo',{parameters:2})]),known=list.find(t=>t.name==='semdor_horario_remarcado'),other=list.find(t=>t.name==='outro_modelo');
 assert.deepEqual(other.labels,['Informação 1','Informação 2']);assert.deepEqual(known.labels,['Primeiro nome','Novo dia e horário']);
});
test('valores obrigatórios, sem quebra de linha e com limite de tamanho',()=>{
 const t=TemplatePicker.catalog([meta('semdor_retorno_contato')])[0];
 assert.ok(TemplatePicker.valid(t,['Maria']));assert.equal(TemplatePicker.valid(t,['']),false);assert.equal(TemplatePicker.valid(t,['a\nb']),false);assert.equal(TemplatePicker.valid(t,['x'.repeat(501)]),false);
});
