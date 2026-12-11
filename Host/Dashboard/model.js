(function(root,factory){
  const api=factory();
  if(typeof module==='object'&&module.exports)module.exports=api;
  else root.InspectorModel=api;
})(typeof globalThis==='object'?globalThis:this,function(){
  'use strict';
  const identity=s=>JSON.stringify([s.identity.sourceId,s.identity.sessionId,s.identity.streamId]);
  class StateModel{
    constructor(limit=12,totalLimit=256){
      this.limit=limit;this.totalLimit=totalLimit;this.clear();
    }
    clear(){this.current=new Map();this.history=new Map();this.staging=null;this.baseline=0;this.revision=0;this.ready=false;}
    apply(frame){
      const s=frame.snapshot;
      switch(frame.kind){
        case 'reset':this.clear();this.baseline=frame.revision;this.staging=new Map();return;
        case 'snapshot':
          if(!this.staging||!s||s.revision!==frame.revision||s.revision>this.baseline)break;
          this.staging.set(identity(s),s);return;
        case 'ready':
          if(!this.staging||frame.revision!==this.baseline)break;
          this.current=this.staging;this.staging=null;this.revision=frame.revision;this.ready=true;
          for(const s of this.current.values())this.remember(s);
          this.trimClosed();return;
        case 'change':
          if(!this.ready||!s||s.revision!==frame.revision||frame.revision!==this.revision+1)break;
          this.current.set(identity(s),s);this.revision=frame.revision;this.remember(s);this.trimClosed();return;
        case 'disconnected':this.clear();return;
      }
      this.clear();throw new Error('Invalid state feed sequence; resynchronization required');
    }
    remember(s){
      const id=identity(s),list=this.history.get(id)||[];
      list.push(s);while(list.length>this.limit)list.shift();this.history.set(id,list);
      let count=0;for(const list of this.history.values())count+=list.length;
      while(count>this.totalLimit){
        let oldest=null;
        for(const [id,list] of this.history){
          if(list.length>1&&(!oldest||list[0].revision<oldest[1][0].revision))oldest=[id,list];
        }
        if(!oldest)break;
        oldest[1].shift();count--;
      }
    }
    trimClosed(){
      const closed=[...this.current.entries()].filter(([,s])=>s.status==='closed').sort((a,b)=>a[1].revision-b[1].revision);
      while(closed.length>32){const [id]=closed.shift();this.current.delete(id);this.history.delete(id);}
    }
    records(id){return this.history.get(id)||[];}
  }
  const pointer=(path,key)=>path+'/'+String(key).replace(/~/g,'~0').replace(/\//g,'~1');
  function flatten(value,max=5000){
    const map=new Map();let truncated=false;
    function walk(node,path,depth){
      if(map.size>=max){truncated=true;return;}
      if(node!==null&&typeof node==='object'&&depth<32&&Object.keys(node).length){
        for(const k of Object.keys(node)){
          if(map.size>=max){truncated=true;break;}
          walk(node[k],pointer(path,k),depth+1);
        }
      }else map.set(path||'/',JSON.stringify(node)??'undefined');
    }
    walk(value,'',0);return {map,truncated};
  }
  function rows(current,previous,compare=false,query='',max=5000){
    const a=flatten(current,max),b=compare?flatten(previous,max):{map:new Map(),truncated:false};
    const keys=new Set([...a.map.keys(),...b.map.keys()]);
    const q=query.toLowerCase(),result=[];
    for(const path of keys){
      const value=a.map.get(path),old=b.map.get(path);
      let kind='same';
      if(compare)kind=!a.map.has(path)?'removed':!b.map.has(path)?'added':value!==old?'changed':'same';
      if(compare&&kind==='same')continue;
      if(q&&![path,value,old].some(x=>String(x??'').toLowerCase().includes(q)))continue;
      result.push({path,value,old,kind});
    }
    return {rows:result,truncated:a.truncated||b.truncated};
  }
  // SSE framing tolerates arbitrary transport chunks, CRLF and multi-line data.
  class SseParser{
    constructor(onFrame,max=524288){this.buffer='';this.data=[];this.size=0;this.onFrame=onFrame;this.max=max;}
    push(chunk){
      this.buffer+=chunk;
      let end;
      while((end=this.buffer.indexOf('\n'))>=0){
        let line=this.buffer.slice(0,end);this.buffer=this.buffer.slice(end+1);
        if(line.endsWith('\r'))line=line.slice(0,-1);
        if(line===''){
          if(this.data.length){const value=this.data.join('\n');this.data=[];this.size=0;this.onFrame(JSON.parse(value));}
        }else if(line.startsWith('data:')){
          let value=line.slice(5);if(value.startsWith(' '))value=value.slice(1);
          this.size+=value.length+1;if(this.size>this.max)throw Error('SSE frame too large');
          this.data.push(value);
        }
      }
      if(this.buffer.length+this.size>this.max)throw Error('SSE frame too large');
    }
  }
  return {StateModel,identity,rows,SseParser};
});
