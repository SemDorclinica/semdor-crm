const {test}=require('node:test');
const assert=require('node:assert/strict');
const {format,createRecorder}=require('../src/Clinica.Crm/wwwroot/reception-media.js');
const tick=()=>new Promise(resolve=>setImmediate(resolve));
function harness({permission,constructorFails=false,formats=['audio/webm;codecs=opus']}={}){
 const state={session:{agent:'ana'},id:'conversation',allowed:true,time:0};
 const stream={stops:0,getTracks(){return [{stop:()=>this.stops++,addEventListener:(name,fn)=>this.ended=fn}];}};
 const events={saved:[],errors:[],opened:0,closed:0,permissionCalls:0};let recorder,timer;
 class Recorder {
  static isTypeSupported(mime){return formats.includes(mime);}
  constructor(input,options){if(constructorFails)throw Error('Constructor failed');this.stream=input;this.mimeType=options.mimeType;this.state='inactive';this.stops=0;recorder=this;}
  start(){this.state='recording';}
  stop(){this.stops++;this.state='inactive';queueMicrotask(()=>{this.ondataavailable({data:new Blob(['fictional audio'])});this.onstop();});}
 }
 const control=createRecorder({Recorder,mediaDevices:{getUserMedia:()=>{events.permissionCalls++;return permission?permission():Promise.resolve(stream);}},
  canKeep:c=>c.session===state.session&&c.id===state.id&&state.allowed,
  onOpen:()=>events.opened++,onClose:()=>events.closed++,onTime:n=>events.seconds=n,
  onSaved:async(blob,extension,context)=>events.saved.push({blob,extension,context}),onError:message=>events.errors.push(message),
  now:()=>state.time,setTimer:fn=>(timer=fn,1),clearTimer:()=>timer=null});
 return {control,state,events,stream,context:{session:state.session,id:state.id},get recorder(){return recorder;},advance(ms){state.time+=ms;timer?.();}};
}
test('format chooses an available container and supports MP4-only recorders',()=>{
 assert.equal(format({isTypeSupported:m=>m==='audio/mp4'}).extension,'m4a');
 assert.equal(format({isTypeSupported:m=>m==='audio/ogg;codecs=opus'}).extension,'ogg');
 assert.equal(format({isTypeSupported:()=>true}).extension,'webm');assert.equal(format({}),null);
});
test('recording previews exactly once and releases tracks even after two stop clicks',async()=>{
 const h=harness();await h.control.start(h.context);h.control.stop();h.control.stop();await tick();
 assert.equal(h.events.saved.length,1);assert.equal(h.recorder.stops,1);assert.equal(h.events.closed,1);assert.equal(h.stream.stops,1);assert.equal(h.control.active,false);
 assert.equal(h.events.saved[0].context,h.context);
});
test('discard and a session switch never prepare an attachment',async()=>{
 for(const kind of ['discard','session','conversation','permission']){
  const h=harness();await h.control.start(h.context);
  if(kind==='session')h.state.session={agent:'bia'};if(kind==='conversation')h.state.id='other';if(kind==='permission')h.state.allowed=false;
  h.control.stop(kind==='discard');await tick();assert.equal(h.events.saved.length,0);assert.equal(h.stream.stops,1);
 }
});
test('permission pending on logout is discarded and its later stream is stopped',async()=>{
 let resolve;const h=harness({permission:()=>new Promise(done=>resolve=done)});
 const pending=h.control.start(h.context);assert.equal(await h.control.start(h.context),false);assert.equal(h.events.permissionCalls,1);
 h.control.cancel();h.state.session={agent:'bia'};resolve(h.stream);assert.equal(await pending,false);
 assert.equal(h.stream.stops,1);assert.equal(h.events.opened,0);assert.equal(h.events.saved.length,0);
});
test('a recorder constructor failure always releases the acquired microphone',async()=>{
 const h=harness({constructorFails:true});assert.equal(await h.control.start(h.context),false);
 assert.equal(h.stream.stops,1);assert.equal(h.control.active,false);assert.equal(h.events.errors.length,1);
});
test('a denied microphone and unsupported format do not leave a running recorder',async()=>{
 const h=harness({permission:async()=>{throw Object.assign(Error('denied'),{name:'NotAllowedError'});}});
 assert.equal(await h.control.start(h.context),false);assert.equal(h.control.active,false);assert.equal(h.events.errors.length,1);
 const no=harness({formats:[]});assert.equal(await no.control.start(no.context),false);assert.equal(no.events.permissionCalls,0);
});
test('two-minute limit stops the recording for review once',async()=>{
 const h=harness();await h.control.start(h.context);h.advance(120000);await tick();
 assert.equal(h.events.seconds,120);assert.equal(h.events.saved.length,1);assert.equal(h.events.closed,1);
});
test('revoked control, disconnected microphone and excessive data cancel without upload',async()=>{
 for(const kind of ['control','disconnect','size']){
  const h=harness();await h.control.start(h.context);
  if(kind==='control'){h.state.allowed=false;h.advance(250);}
  if(kind==='disconnect')h.stream.ended();
  if(kind==='size')h.recorder.ondataavailable({data:{size:17*1024*1024}});
  await tick();assert.equal(h.events.saved.length,0);assert.equal(h.stream.stops,1);assert.equal(h.control.active,false);
 }
});
test('discard arriving after Stop but before final data still prevents upload',async()=>{
 const h=harness();await h.control.start(h.context);h.control.stop();h.control.cancel();await tick();assert.equal(h.events.saved.length,0);
});
