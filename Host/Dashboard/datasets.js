(function(){
  'use strict';
  const {DatasetCache,identity}=window.DatasetModel;
  const {SseParser,rows}=window.InspectorModel;
  const $=id=>document.getElementById(id);
  let request=null,discovery=null,feed=null,definitions=[],cache=null,selected=null,epoch=0,scheduled=false;
  const el=(tag,text,cls)=>{const e=document.createElement(tag);if(text!==undefined)e.textContent=text;if(cls)e.className=cls;return e;};
  const status=(text,state='')=>{$('dataset-status').textContent=text;$('dataset-status').dataset.state=state;};
  const clear=()=>{cache=null;selected=null;schedule();};
  function schedule(){if(!scheduled){scheduled=true;requestAnimationFrame(()=>{scheduled=false;render();});}}
  function stop(){
    ++epoch;discovery?.abort();feed?.abort();discovery=feed=null;request=null;definitions=[];clear();
    $('dataset-family').replaceChildren(new Option('Connect to load datasets',''));
    $('dataset-family').disabled=true;$('dataset-retry').disabled=true;
    status('Disconnected');$('dataset-description').textContent='Select a normalized dataset family.';
  }
  function wait(ms,signal){
    return new Promise(resolve=>{
      if(signal.aborted){resolve();return;}
      const done=()=>{clearTimeout(timer);signal.removeEventListener('abort',done);resolve();};
      const timer=setTimeout(done,ms);signal.addEventListener('abort',done,{once:true});
    });
  }
  function start(fetcher){
    if(request)return;
    request=fetcher;load();
  }
  async function load(){
    if(!request)return;
    const run=++epoch;discovery?.abort();feed?.abort();feed=null;clear();
    const ac=new AbortController();discovery=ac;
    $('dataset-family').disabled=true;$('dataset-retry').disabled=true;status('Loading catalog');
    try{
      const response=await request('/api/v1/datasets',ac.signal);
      if(!response.ok)throw Error('Catalog HTTP '+response.status);
      const data=await response.json();
      if(run!==epoch)return;
      if(!Array.isArray(data))throw Error('Invalid dataset catalog');
      definitions=data;
      const select=$('dataset-family');select.replaceChildren();
      definitions.forEach((d,i)=>select.append(new Option(d.module+'/'+d.name+' · v'+d.schemaVersion,String(i))));
      select.disabled=definitions.length===0;
      if(!definitions.length){status('No dataset definitions');return;}
      select.value='0';subscribe();
    }catch(e){if(run===epoch&&!ac.signal.aborted)status(e.message,'error');}
    finally{if(run===epoch)$('dataset-retry').disabled=false;}
  }
  async function subscribe(){
    if(!request)return;
    const definition=definitions[Number($('dataset-family').value)];
    if(!definition)return;
    const run=++epoch;feed?.abort();const ac=new AbortController();feed=ac;
    $('dataset-retry').disabled=false;
    const signal=ac.signal,path='/api/v1/datasets/'+encodeURIComponent(definition.module)+'/'+encodeURIComponent(definition.name)+'/feed';
    clear();$('dataset-description').textContent=definition.model+' · schema '+definition.schemaVersion+' · '+definition.interfaces.join(', ');
    let delay=250;
    while(run===epoch&&!signal.aborted){
      try{
        status('Synchronizing');
        const response=await request(path,signal);
        if(run!==epoch)return;
        if([400,401,403,404].includes(response.status)){status('Feed HTTP '+response.status,'error');return;}
        if(!response.ok||!response.body||!response.headers.get('content-type')?.includes('text/event-stream'))
          throw Error('Invalid feed response: '+response.status);
        cache=new DatasetCache(definition);
        const decoder=new TextDecoder(),reader=response.body.getReader();
        const parser=new SseParser(frame=>{
          if(run!==epoch)return;
          cache.apply(frame);
          if(frame.kind==='reset')selected=null;
          if(frame.kind==='ready'){status('Live','connected');delay=250;}
          schedule();
        });
        try{
          while(run===epoch){
            const part=await reader.read();if(part.done)break;
            parser.push(decoder.decode(part.value,{stream:true}));
          }
        }finally{await reader.cancel().catch(()=>{});reader.releaseLock();}
        if(run!==epoch)return;
        throw Error('Feed disconnected');
      }catch(e){
        if(run!==epoch||signal.aborted)return;
        clear();status(e.message+' — reconnecting','error');
        await wait(delay,signal);delay=Math.min(8000,delay*2);
      }
    }
  }
  function render(){
    const items=cache?.ready?[...cache.current.values()]:[];
    const q=$('dataset-search').value.toLowerCase(),list=$('dataset-instances');
    $('dataset-count').textContent=String(items.length);
    $('dataset-revision').textContent=cache?.ready?'Revision '+cache.revision:'Revision —';
    if(selected&&!cache?.current.has(selected))selected=null;
    const filtered=items.filter(d=>[d.identity.sourceId,d.identity.sessionId,d.identity.streamId].some(s=>s.toLowerCase().includes(q)));
    if(!selected&&filtered.length)selected=identity(filtered[0].identity);
    list.replaceChildren();
    for(const d of filtered){
      const id=identity(d.identity),b=el('button');
      b.type='button';b.setAttribute('aria-current',String(id===selected));
      const name=el('span',d.identity.sourceId);name.append(el('br'),el('small',d.identity.streamId));
      b.append(name,el('small','#'+d.revision));
      b.addEventListener('click',()=>{selected=id;schedule();});list.append(b);
    }
    if(!filtered.length)list.append(el('p',cache?.ready?'No active matching instances.':'Waiting for a synchronized baseline.','empty'));
    const record=selected&&cache?.ready?cache.current.get(selected):null;
    const detail=$('dataset-json'),meta=$('dataset-meta');detail.replaceChildren();meta.replaceChildren();
    $('dataset-copy').disabled=!record;
    if(!record){detail.append(el('p','No dataset selected.','empty'));return;}
    for(const [label,value] of [['Source',record.identity.sourceId],['Session',record.identity.sessionId],['Stream',record.identity.streamId],
      ['Generation',record.generation],['Revision',record.revision],['Updated',record.dataUpdatedAt?new Date(record.dataUpdatedAt).toLocaleTimeString():'—']]){
      const m=el('div',undefined,'metric');m.append(el('span',label),el('strong',String(value)));meta.append(m);
    }
    const result=rows(record.value,undefined,false,$('dataset-field-search').value);
    for(const row of result.rows.slice(0,1500)){
      const e=el('div',undefined,'json-row');e.append(el('span',row.path,'json-path'),el('span',row.value,'json-value'));detail.append(e);
    }
    if(!result.rows.length)detail.append(el('p','No matching fields.','empty'));
    if(result.truncated||result.rows.length>1500)detail.append(el('p','Display limited. Copy JSON for the complete dataset.','empty'));
  }
  $('dataset-family').addEventListener('change',subscribe);
  $('dataset-retry').addEventListener('click',load);
  $('dataset-search').addEventListener('input',schedule);
  $('dataset-field-search').addEventListener('input',schedule);
  $('dataset-copy').addEventListener('click',async()=>{
    const record=selected&&cache?.ready?cache.current.get(selected):null;if(!record)return;
    try{await navigator.clipboard.writeText(JSON.stringify(record,null,2));$('dataset-copy').textContent='Copied';setTimeout(()=>$('dataset-copy').textContent='Copy JSON',1200);}
    catch{status('Clipboard unavailable','error');}
  });
  window.DatasetInspector={start,stop};stop();
})();
