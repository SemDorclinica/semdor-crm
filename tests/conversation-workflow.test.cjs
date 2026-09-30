const {test}=require('node:test');const assert=require('node:assert/strict');
const {historyMatches,followupLabel}=require('../src/Clinica.Crm/wwwroot/conversation-workflow.js');
test('history filters distinguish notes, messages and all supported attachment references',()=>{
 const note={direction:'note',text:'Anexo entregue'},text={direction:'in',text:'PDF'},media=[{direction:'in',mediaUrl:'/media'},{direction:'out',attachmentId:'id'},{direction:'in',fileName:'atestado.pdf'}];
 assert.equal(historyMatches(note,'notes'),true);assert.equal(historyMatches(note,'messages'),false);assert.equal(historyMatches(note,'attachments'),false);
 assert.equal(historyMatches(text,'attachments'),false);assert.equal(historyMatches(text,'messages'),true);for(const item of media)assert.equal(historyMatches(item,'attachments'),true);
 for(const item of [note,text,...media])assert.equal(historyMatches(item,'all'),true);
});
test('due reminders are visible at the exact deadline and legacy records retain a useful label',()=>{
 const at=Date.parse('2026-10-01T15:00:00Z'),c={followupState:'later',resumeAt:'2026-10-01T15:00:00Z'};
 assert.equal(followupLabel(c,at-1),'Retomar depois');assert.equal(followupLabel(c,at),'Retorno vencido');assert.equal(followupLabel({},at),'Precisa de resposta');
 assert.equal(followupLabel({followupState:'waiting-team'},at),'Aguardando equipe');
});
