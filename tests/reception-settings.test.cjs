'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const S=require('../src/Clinica.Crm/wwwroot/reception-settings.js');

test('prévia mostra a mensagem e a lista numerada com descrições, como o paciente recebe',()=>{
 assert.equal(S.preview(' Olá! ',[{label:'Clínica SemDor',description:'Dor'},{label:'',description:''}]),'Olá!\n\n1. Clínica SemDor\nDor\n\n2. Nova opção');
});
test('as 4 opções da SemDor vêm na ordem da saudação, sem ninguém responsável por elas',()=>{
 const out=S.preset();
 assert.deepEqual(out.map(s=>s.label),['Clínica SemDor','SemDor Acupuntura','Clínica Mater Yang','Outras especialidades']);
 assert.ok(out.every(s=>!('agentId' in s)&&!('coverAgentIds' in s)),'opção não tem responsável nem cobertura');
 assert.ok(out.every(s=>s.label.length<=24),'o nome cabe na lista do WhatsApp');
 out[0].label='mudou';assert.equal(S.preset()[0].label,'Clínica SemDor','cada chamada devolve uma cópia');
});
test('opções vêm da configuração salva com grupo e especialidade, e o responsável antigo fica para trás',()=>{
 assert.deepEqual(S.fromConfig({options:[{label:'A',description:'d',agentId:'bia',coverAgentIds:['caio'],specialtyCode:'X',group:'G'}]}),
  [{label:'A',description:'d',specialtyCode:'X',group:'G'}]);
 assert.deepEqual(S.fromConfig({}),[]);assert.deepEqual(S.fromConfig(null),[]);
});
test('cada opção diz em que filtro da lista a conversa aparece',()=>{
 assert.equal(S.filterHint('Clínica Mater Yang'),'A conversa aparece no filtro «Clínica Mater Yang» da lista.');
 assert.match(S.filterHint(''),/Dê um nome/);
});
