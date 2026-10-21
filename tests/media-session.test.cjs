const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs');
const vm=require('node:vm');
const code=fs.readFileSync('src/Clinica.Crm/wwwroot/app.js','utf8');
function portion(start,end){const i=code.indexOf(start);assert.ok(i>=0);return code.slice(i,code.indexOf(end,i));}
function mediaHarness(api){
 const handlers={},elements={fileInput:{value:'chosen',files:[new Blob(['%PDF-fictional'])],click(){this.clicked=true;}}},notices=[],saved=[];
 const session={agentId:'ana',csrf:'synthetic'},current={id:'one',agentId:'ana',closed:false,lastIncoming:new Date().toISOString()};
 const c={api,session,current,page:'inbox',compose:'reply',busy:false,refreshPromise:null,mediaUploadPending:null,attachmentPickerContext:null,
  FormData,$:id=>elements[id],on:(id,event,fn)=>handlers[id+':'+event]=fn,own:c=>c.agentId===session.agentId&&!c.closed,
  run:async fn=>fn(),richDraft:()=>({}),setRich:(id,value)=>saved.push({id,value}),toast:text=>notices.push(text),recordingController:{cancel(){this.cancelled=true;}}};
 vm.createContext(c);vm.runInContext(portion("on('attachFile','click'",'\ndocument.addEventListener'),c);return {c,handlers,elements,notices,saved};
}
test('a delayed file chooser stays bound to its original conversation and account',async()=>{
 for(const swap of ['conversation','session']){
  let calls=0;const h=mediaHarness(async()=>{calls++;});h.handlers['attachFile:click']();assert.equal(h.elements.fileInput.clicked,true);
  if(swap==='conversation')h.c.current={...h.c.current,id:'two'};else h.c.session={agentId:'bia'};
  await h.handlers['fileInput:change']();assert.equal(calls,0);assert.equal(h.elements.fileInput.value,'');assert.equal(h.saved.length,0);
 }
});
test('an upload finishing after navigation cannot attach its result to another draft',async()=>{
 let finish;const h=mediaHarness(()=>new Promise(r=>finish=r));const context={id:'one',session:h.c.session};
 const job=h.c.upload(new Blob(['synthetic']),context);h.c.current={...h.c.current,id:'two'};finish({id:'file'});await job;
 assert.equal(h.saved.length,0);assert.equal(h.notices.length,0);
});
test('a prepared file requires fresh ownership and remains a draft without sending',async()=>{
 for(const owner of ['ana','bia']){
  const paths=[];let h;h=mediaHarness(async path=>{paths.push(path);return path.endsWith('/attachments')?{id:'file'}:{...h.c.current,agentId:owner};});
  const promise=h.c.upload(new Blob(['synthetic']),{id:'one',session:h.c.session});
  if(owner==='ana'){await promise;assert.equal(h.saved[0].value.attachment.id,'file');assert.ok(h.notices[0].includes('clique em Enviar'));}
  else {await assert.rejects(promise,/atendimento mudou/);assert.equal(h.saved.length,0);}
  assert.equal(paths.length,2);assert.equal(paths.some(p=>p.endsWith('/reply')),false);
 }
});
test('recorded upload waits for refresh, runs once, and carries the recording flag',async()=>{
 const bodies=[];let h;h=mediaHarness(async (path,body)=>{if(body)bodies.push(body);return body?{id:'file'}:h.c.current;});
 h.c.mediaUploadPending={file:new Blob(['synthetic']),context:{id:'one',session:h.c.session}};h.c.refreshPromise=Promise.resolve();
 h.c.flushMediaUpload();assert.equal(bodies.length,0);h.c.refreshPromise=null;await h.c.flushMediaUpload();await h.c.flushMediaUpload();
 assert.equal(bodies.length,1);assert.equal(bodies[0].get('recording'),'true');assert.equal(h.saved.length,1);
});
test('logout or context cancellation clears pending picker and recording work',()=>{
 const h=mediaHarness(()=>{throw Error('Unexpected upload');});h.handlers['attachFile:click']();h.c.mediaUploadPending={file:'fake'};
 h.c.cancelMediaWork();assert.equal(h.c.attachmentPickerContext,null);assert.equal(h.c.mediaUploadPending,null);assert.equal(h.c.recordingController.cancelled,true);
});
test('late API response including a 401 cannot clear or expose data in a replacement session',async()=>{
 for(const status of [200,401]){
  let finish;const calls=[];const current={agentId:'ana',csrf:'synthetic'};
  const c={session:current,FormData,fetch:async(url,options)=>{calls.push({url,options});return new Promise(r=>finish=r);},cancelMediaWork(){throw Error('Old session must not clear new state');}};
  vm.createContext(c);vm.runInContext(portion('async function api(','\nconst presence='),c);
  const response=c.api('conversations/one');c.session={agentId:'bia',csrf:'new-token'};
  finish({ok:status===200,status,json:async()=>({id:'one',error:'Synthetic unauthorized'})});
  await assert.rejects(response,e=>e.staleSession===true);assert.equal(c.session.agentId,'bia');assert.equal(calls.length,1);
 }
});
test('multipart API requests retain CSRF and let the browser create the boundary',async()=>{
 let request;const c={session:{agentId:'ana',csrf:'synthetic'},FormData,fetch:async(url,options)=>{request=options;return {ok:true,json:async()=>({id:'file'})};}};
 vm.createContext(c);vm.runInContext(portion('async function api(','\nconst presence='),c);const form=new FormData();form.append('file',new Blob(['synthetic']));
 assert.equal((await c.api('conversations/one/attachments',form)).id,'file');assert.equal(request.body,form);
 assert.equal(request.headers['X-CSRF-TOKEN'],'synthetic');assert.equal(request.headers['Content-Type'],undefined);
});
test('unauthorized current session stops presence before exposing the login screen',async()=>{
 const elements=new Map(),cleared=[],tools={hidden:false};const c={session:{agentId:'ana',csrf:'synthetic'},FormData,
  fetch:async url=>url==='/api/session'?{json:async()=>({agentId:null,csrf:'fresh'})}:{ok:false,status:401,json:async()=>({error:'Sessão encerrada'})},
  conversationWorkflow:{reset:()=>cleared.push('conversation-workflow')},presence:{stop:()=>cleared.push('presence')},cancelMediaWork:()=>cleared.push('media'),navigation:{cancel:()=>cleared.push('navigation')},
  clearAi(){},clearQuality(){},clearClinic(){},current:{id:'synthetic'},drafts:new Map([['one','draft']]),pending:new Map(),richDrafts:new Map(),readCounts:new Map(),
  notificationReady:true,recallData:{},operationsData:{},recallDirty:false,usageDirty:false,recallVersion:1,usageVersion:1,
  $:id=>{if(!elements.has(id))elements.set(id,{hidden:false});return elements.get(id);},document:{querySelector:()=>tools,querySelectorAll:()=>[]}};
 vm.createContext(c);vm.runInContext(portion('async function api(','\nconst presence='),c);await assert.rejects(c.api('conversations'),e=>e.status===401);
 assert.equal(cleared[0],'presence');assert.equal(c.session.agentId,null);assert.equal(elements.get('workspace').hidden,true);assert.equal(elements.get('login').hidden,false);assert.equal(c.drafts.size,0);
});
test('leaving the page guards recordings, pending uploads and drafts without stale recorder references',()=>{
 for(const kind of ['idle','recording','upload','busy','draft','settings']){
  let handler;const c={window:{addEventListener:(name,fn)=>handler=fn},remember(){},drafts:new Map(),pending:new Map(),richDrafts:new Map(),
   busy:kind==='busy',recordingController:{active:kind==='recording'},mediaUploadPending:kind==='upload'?{}:null,attachmentPickerContext:null,
   qualityDirty:false,flowDirty:false,receptionSettings:{isDirty:()=>kind==='settings'},aiConfigDirty:false};if(kind==='draft')c.richDrafts.set('one',{attachment:'synthetic'});
  vm.createContext(c);vm.runInContext(portion("window.addEventListener('beforeunload'","\non('replyText'"),c);
  let prevented=false;handler({preventDefault(){prevented=true;}});assert.equal(prevented,kind!=='idle');
 }
});
