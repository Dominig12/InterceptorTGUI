(function(root,factory){
  const api=factory();
  if(typeof module==='object'&&module.exports)module.exports=api;
  else root.DatasetModel=api;
})(typeof globalThis==='object'?globalThis:this,function(){
  'use strict';
  function identity(i){
    if(!i||![i.sourceId,i.sessionId,i.streamId].every(v=>typeof v==='string'&&v.length))
      throw Error('Invalid dataset identity');
    return JSON.stringify([i.sourceId,i.sessionId,i.streamId]);
  }
  class DatasetCache{
    constructor(definition){this.definition=definition;this.clear();}
    clear(){this.current=new Map();this.staging=null;this.ready=false;this.revision=0;this.baseline=0;this.lastSnapshot=0;}
    validate(frame){
      const d=frame.dataset,k=this.definition;
      if(!d||frame.identity!=null||d.module!==k.module||d.name!==k.name||d.schemaVersion!==k.schemaVersion||
        d.revision!==frame.revision||!Number.isSafeInteger(d.generation)||d.generation<1||d.value==null)
        throw Error('Invalid dataset schema');
      return identity(d.identity);
    }
    apply(frame){
      try{
        const rev=frame.revision;
        if(!Number.isSafeInteger(rev)||rev<0)throw Error('Invalid revision');
        switch(frame.kind){
          case 'disconnected':this.clear();return;
          case 'reset':
            if(frame.dataset!=null||frame.identity!=null)break;
            this.clear();this.baseline=rev;this.staging=new Map();return;
          case 'snapshot':{
            if(!this.staging||rev<=this.lastSnapshot||rev>this.baseline)break;
            const id=this.validate(frame);
            if(this.staging.has(id))break;
            this.staging.set(id,frame.dataset);this.lastSnapshot=rev;return;
          }
          case 'ready':
            if(!this.staging||rev!==this.baseline||frame.dataset!=null||frame.identity!=null)break;
            this.current=this.staging;this.staging=null;this.ready=true;this.revision=rev;return;
          case 'upsert':
            if(!this.ready||rev<=this.revision)break;
            this.current.set(this.validate(frame),frame.dataset);this.revision=rev;return;
          case 'remove':
            if(!this.ready||rev<=this.revision||frame.dataset!=null||!this.current.delete(identity(frame.identity)))break;
            this.revision=rev;return;
        }
        throw Error('Invalid dataset feed sequence');
      }catch(e){this.clear();throw e;}
    }
  }
  return {DatasetCache,identity};
});
