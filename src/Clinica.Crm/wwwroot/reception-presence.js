'use strict';
((root,factory)=>{if(typeof module==='object'&&module.exports)module.exports=factory();else root.ReceptionPresence=factory();})(typeof globalThis!=='undefined'?globalThis:this,()=>{
 function label({available=true,connected=false,reached=false}){return !available?'Pausado':!connected?'Desconectado':reached?'Limite atingido':'Disponível';}
 function create({send,onChange=()=>{},now=()=>performance.now(),timers={setInterval:(fn,ms)=>globalThis.setInterval(fn,ms),clearInterval:id=>globalThis.clearInterval(id),setTimeout:(fn,ms)=>globalThis.setTimeout(fn,ms),clearTimeout:id=>globalThis.clearTimeout(id)}}){
  let owner=null,generation=0,until=0,pending=null,pulseTimer=null,leaseTimer=null,lastState=false;
  const connected=()=>owner!==null&&until>now();
  function notify(){const state=connected();if(state!==lastState){lastState=state;onChange(state);}}
  function stop(){owner=null;generation++;until=0;pending?.controller.abort();pending=null;timers.clearInterval(pulseTimer);timers.clearInterval(leaseTimer);pulseTimer=leaseTimer=null;notify();}
  async function pulse(){
   if(owner===null)return false;if(pending)return pending.promise;
   const request={generation,sentAt:now(),controller:new AbortController(),promise:null};pending=request;
   const timeout=timers.setTimeout(()=>request.controller.abort(),10000);
   request.promise=(async()=>{
    try{const result=await send(request.controller.signal);
     if(request.generation!==generation||owner===null||request.controller.signal.aborted)return false;
     if(result?.connected!==true||!Number.isFinite(result.leaseSeconds)||result.leaseSeconds<=0||result.leaseSeconds>120)throw Error('Confirmação de conexão inválida.');
     // Count from submission, conservatively discounting network/response delay.
     until=request.sentAt+result.leaseSeconds*1000;notify();return connected();
    }catch{if(request.generation===generation){until=0;notify();}return false;}
    finally{timers.clearTimeout(timeout);if(pending===request)pending=null;}
   })();return request.promise;
  }
  function start(nextOwner){stop();if(!nextOwner)return Promise.resolve(false);owner=nextOwner;
   // Runs while a dialog, recording or upload is open; page refresh is unrelated.
   pulseTimer=timers.setInterval(()=>{void pulse();},25000);leaseTimer=timers.setInterval(notify,5000);return pulse();
  }
  function invalidate(){until=0;pending?.controller.abort();notify();}
  return {start,stop,pulse,connected,invalidate};
 }
 return {create,label};
});
