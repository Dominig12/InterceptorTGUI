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
    $('dataset-family').replaceChildren(new Option('Подключитесь к службе',''));
    $('dataset-family').disabled=true;$('dataset-retry').disabled=true;
    status('Нет подключения');$('dataset-description').textContent='Выберите набор в списке.';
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
    $('dataset-family').disabled=true;$('dataset-retry').disabled=true;status('Загрузка каталога…');
    try{
      const response=await request('/api/v1/datasets',ac.signal);
      if(!response.ok)throw Error('Каталог · HTTP '+response.status);
      const data=await response.json();
      if(run!==epoch)return;
      if(!Array.isArray(data))throw Error('Некорректный каталог');
      definitions=data;
      const select=$('dataset-family');select.replaceChildren();
      definitions.forEach((d,i)=>select.append(new Option(d.module+'/'+d.name+' · v'+d.schemaVersion,String(i))));
      select.disabled=definitions.length===0;
      if(!definitions.length){status('Нет наборов');return;}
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
    clear();$('dataset-description').textContent=definition.model+' · схема '+definition.schemaVersion+' · '+definition.interfaces.join(', ');
    let delay=250;
    while(run===epoch&&!signal.aborted){
      try{
        status('Синхронизация…');
        const response=await request(path,signal);
        if(run!==epoch)return;
        if([400,401,403,404].includes(response.status)){status('Поток · HTTP '+response.status,'error');return;}
        if(!response.ok||!response.body||!response.headers.get('content-type')?.includes('text/event-stream'))
          throw Error('Ошибка потока · HTTP '+response.status);
        cache=new DatasetCache(definition);
        const decoder=new TextDecoder(),reader=response.body.getReader();
        const parser=new SseParser(frame=>{
          if(run!==epoch)return;
          cache.apply(frame);
          if(frame.kind==='reset')selected=null;
          if(frame.kind==='ready'){status('В сети','connected');delay=250;}
          schedule();
        });
        try{
          while(run===epoch){
            const part=await reader.read();if(part.done)break;
            parser.push(decoder.decode(part.value,{stream:true}));
          }
        }finally{await reader.cancel().catch(()=>{});reader.releaseLock();}
        if(run!==epoch)return;
        throw Error('Поток прерван');
      }catch(e){
        if(run!==epoch||signal.aborted)return;
        clear();status(e.message+' · переподключение','error');
        await wait(delay,signal);delay=Math.min(8000,delay*2);
      }
    }
  }
  function render(){
    const items=cache?.ready?[...cache.current.values()]:[];
    const q=$('dataset-search').value.toLowerCase(),list=$('dataset-instances');

    $('dataset-revision').textContent=cache?.ready?'Версия '+cache.revision:'Версия —';
    if(selected&&!cache?.current.has(selected))selected=null;
    const filtered=items.filter(d=>[d.identity.sourceId,d.identity.sessionId,d.identity.streamId].some(s=>s.toLowerCase().includes(q)));
    $('dataset-count').textContent=String(filtered.length);
    if(!filtered.some(d=>identity(d.identity)===selected))selected=filtered.length?identity(filtered[0].identity):null;
    list.replaceChildren();
    for(const d of filtered){
      const id=identity(d.identity),b=el('button');
      b.type='button';b.setAttribute('aria-current',String(id===selected));
      const name=el('span',d.identity.sourceId);name.append(el('br'),el('small',d.identity.streamId));
      b.append(name,el('small','#'+d.revision));
      b.addEventListener('click',()=>{selected=id;schedule();});list.append(b);
    }
    if(!filtered.length)list.append(el('p',cache?.ready?'Подходящих устройств нет.':'Ожидание данных…','empty'));
    const record=selected&&cache?.ready?cache.current.get(selected):null;
    const detail=$('dataset-json'),meta=$('dataset-meta');detail.replaceChildren();meta.replaceChildren();
    $('dataset-copy').disabled=!record;
    if(!record){detail.append(el('p','Нет данных для отображения.','empty'));return;}
    for(const [label,value] of [['Источник',record.identity.sourceId],['Сеанс',record.identity.sessionId],['Поток',record.identity.streamId],
      ['Поколение',record.generation],['Версия',record.revision],['Обновление',record.dataUpdatedAt?new Date(record.dataUpdatedAt).toLocaleTimeString():'—']]){
      const m=el('div',undefined,'metric');m.append(el('span',label),el('strong',String(value)));meta.append(m);
    }
    const result=rows(record.value,undefined,false,$('dataset-field-search').value);
    for(const row of result.rows.slice(0,1500)){
      const e=el('div',undefined,'json-row');e.append(el('span',row.path,'json-path'),el('span',row.value,'json-value'));detail.append(e);
    }
    if(!result.rows.length)detail.append(el('p','Поля не найдены.','empty'));
    if(result.truncated||result.rows.length>1500)detail.append(el('p','Показана часть полей. Скопируйте JSON для получения всех данных.','empty'));
  }
  $('dataset-family').addEventListener('change',subscribe);
  $('dataset-retry').addEventListener('click',load);
  $('dataset-search').addEventListener('input',schedule);
  $('dataset-field-search').addEventListener('input',schedule);
  $('dataset-copy').addEventListener('click',async()=>{
    const record=selected&&cache?.ready?cache.current.get(selected):null;if(!record)return;
    try{await navigator.clipboard.writeText(JSON.stringify(record,null,2));$('dataset-copy').textContent='Готово';setTimeout(()=>$('dataset-copy').textContent='Скопировать JSON',1200);}
    catch{status('Буфер обмена недоступен','error');}
  });
  window.DatasetInspector={start,stop};stop();
})();
