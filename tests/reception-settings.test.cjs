'use strict';
const test=require('node:test'),assert=require('node:assert/strict');
const S=require('../src/Clinica.Crm/wwwroot/reception-settings.js');

test('aviso do setor: sem ninguém, sem cobertura e completo',()=>{
 assert.match(S.warning({agentId:null,coverAgentIds:[]}),/Sem responsável/);
 assert.match(S.warning({agentId:'bia',coverAgentIds:['bia']}),/Sem cobertura/);
 assert.equal(S.warning({agentId:'bia',coverAgentIds:['caio']}),'');
 assert.equal(S.warning({agentId:null,coverAgentIds:['caio','duda']}),'');
});
test('prévia mostra a mensagem e a lista numerada com descrições, como o paciente recebe',()=>{
 assert.equal(S.preview(' Olá! ',[{label:'Clínica SemDor',description:'Dor'},{label:'',description:''}]),'Olá!\n\n1. Clínica SemDor\nDor\n\n2. Novo setor');
});
test('os 4 setores da SemDor mantêm quem já respondia pelo mesmo nome ou pela mesma especialidade',()=>{
 const out=S.preset([{label:'Acupuntura',specialtyCode:'Acupuntura',agentId:'bia',coverAgentIds:['caio']},{label:'Clínica Mater Yang',specialtyCode:'',agentId:'duda',coverAgentIds:[]}]);
 assert.deepEqual(out.map(s=>s.label),['Clínica SemDor','SemDor Acupuntura','Clínica Mater Yang','Outras especialidades']);
 assert.equal(out[1].agentId,'bia');assert.deepEqual(out[1].coverAgentIds,['caio']);assert.equal(out[2].agentId,'duda');assert.equal(out[0].agentId,null);
 assert.ok(out.every(s=>s.label.length<=24),'o nome cabe na lista do WhatsApp');
});
test('setores vêm da configuração salva com grupo e especialidade preservados',()=>{
 assert.deepEqual(S.fromConfig({options:[{label:'A',description:'d',agentId:'bia',coverAgentIds:['caio'],specialtyCode:'X',group:'G'}]}),
  [{label:'A',description:'d',agentId:'bia',coverAgentIds:['caio'],specialtyCode:'X',group:'G'}]);
});
