(function(){
  'use strict';
  const {StateModel,identity,rows,SseParser}=window.InspectorModel;
  const $=id=>document.getElementById(id);
  const model=new StateModel();
  let selected=null,key='',controller=null,runId=0,view='inspector',catalog=[],scheduled=false;
  let revisionChoice='live',treeSignature='',treeOpen=new Set(),knownGroups=new Set();
  const status=(label,state)=>{$('connection').textContent=label;$('connection').dataset.state=state;};
  const error=text=>{$('error').hidden=!text;$('error').textContent=text||'';};
  const make=(tag,text,cls)=>{const e=document.createElement(tag);if(text!==undefined)e.textContent=text;if(cls)e.className=cls;return e;};
  function request(path,signal){return fetch(path,{headers:{Authorization:'Bearer '+key},cache:'no-store',signal,credentials:'omit'});}
  async function get(path,signal){
    const r=await request(path,signal);if(!r.ok)throw Error('HTTP '+r.status);return r.json();
  }
  function schedule(){if(!scheduled){scheduled=true;requestAnimationFrame(()=>{scheduled=false;render();});}}
  function setControls(connected){$('connect').disabled=connected;$('disconnect').disabled=!connected;$('key').disabled=connected;}
  function stop(){
    ++runId;controller?.abort();controller=null;key='';$('key').value='';model.clear();
    selected=null;revisionChoice='live';catalog=[];treeOpen.clear();knownGroups.clear();treeSignature='';
    $('metrics').replaceChildren();$('diagnostics-json').textContent='';$('catalog-list').replaceChildren();clearSourceHealth();window.DatasetInspector.stop();
    setControls(false);status('Disconnected','');error('');schedule();
  }
  function sleep(ms,signal){
    return new Promise(resolve=>{
      if(signal.aborted){resolve();return;}
      const done=()=>{clearTimeout(timer);signal.removeEventListener('abort',done);resolve();};
      const timer=setTimeout(done,ms);signal.addEventListener('abort',done,{once:true});
    });
  }
  async function connect(){
    const supplied=$('key').value.trim();if(!supplied){error('Enter the service read key.');return;}
    stop();key=supplied;const my=++runId;controller=new AbortController();const signal=controller.signal;
    setControls(true);status('Connecting','');let delay=250;
    while(my===runId&&!signal.aborted){
      try{
        const r=await request('/api/v1/state-feed',signal);
        if(my!==runId)return;
        if(r.status===401||r.status===403){stop();error('Access denied. Check the read key.');return;}
        if(!r.ok||!r.body)throw Error('State feed HTTP '+r.status);
        if(!r.headers.get('content-type')?.includes('text/event-stream'))throw Error('Invalid state feed response');
        status('Synchronizing','');
        const reader=r.body.getReader(),decoder=new TextDecoder();
        const parser=new SseParser(frame=>{
          if(my!==runId)return;
          if(frame.kind==='reset'){revisionChoice='live';selected=null;}
          model.apply(frame);
          if(frame.kind==='ready'){status('Connected','connected');error('');delay=250;if(view==='datasets')window.DatasetInspector.start(request);else if(view!=='inspector')refreshView();}
          schedule();
        });
        try{
          while(my===runId){
            const part=await reader.read();if(part.done)break;
            parser.push(decoder.decode(part.value,{stream:true}));
          }
        }finally{await reader.cancel().catch(()=>{});reader.releaseLock();}
        if(my!==runId)return;
        throw Error('State feed disconnected');
      }catch(e){
        if(my!==runId||signal.aborted)return;
        model.clear();selected=null;revisionChoice='live';catalog=[];
        $('metrics').replaceChildren();$('diagnostics-json').textContent='';$('catalog-list').replaceChildren();clearSourceHealth();window.DatasetInspector.stop();
        status('Reconnecting','error');error(e.message+' — reconnecting automatically.');schedule();
        await sleep(delay,signal);delay=Math.min(8000,delay*2);
      }
    }
  }
  function group(parent,label,id){
    const d=make('details');d.open=treeOpen.has(id)||!knownGroups.has(id);knownGroups.add(id);
    if(d.open)treeOpen.add(id);
    d.addEventListener('toggle',()=>{if(d.open)treeOpen.add(id);else treeOpen.delete(id);});
    d.append(make('summary',label));parent.append(d);return d;
  }
  function renderTree(){
    const q=$('search').value.toLowerCase(),closed=$('show-closed').checked;
    const items=[...model.current.values()].filter(s=>(closed||s.status!=='closed')&&
      [s.interfaceName,s.windowKey,s.identity.sourceId,s.identity.sessionId,s.identity.streamId,s.status].some(v=>String(v).toLowerCase().includes(q)));
    items.sort((a,b)=>a.identity.sourceId.localeCompare(b.identity.sourceId)||a.identity.sessionId.localeCompare(b.identity.sessionId)||a.interfaceName.localeCompare(b.interfaceName)||a.identity.streamId.localeCompare(b.identity.streamId));
    $('count').textContent=String(items.length);
    const signature=JSON.stringify([selected,model.ready,items.map(s=>[identity(s),s.interfaceName,s.windowKey,s.status])]);
    if(signature===treeSignature)return;treeSignature=signature;
    const tree=$('tree');tree.replaceChildren();
    if(!items.length){tree.append(make('p',model.ready?'No matching interfaces. Open an authorized interface or use a replay fixture.':'Connect to the local service.','empty'));return;}
    const groups=new Map();
    for(const s of items){
      const source=s.identity.sourceId,session=s.identity.sessionId;
      const sourceKey=JSON.stringify([source]),sessionKey=JSON.stringify([source,session]);
      if(!groups.has(sourceKey))groups.set(sourceKey,group(tree,source,sourceKey));
      if(!groups.has(sessionKey))groups.set(sessionKey,group(groups.get(sourceKey),session,sessionKey));
      const id=identity(s),b=make('button');b.type='button';b.setAttribute('aria-current',String(id===selected));
      const label=make('span',s.interfaceName);label.append(make('br'),make('small',s.windowKey));
      const badge=make('span',s.status,'pill');badge.dataset.state=s.status;b.append(label,badge);
      b.addEventListener('click',()=>{selected=id;revisionChoice='live';schedule();});
      groups.get(sessionKey).append(b);
    }
    // Keep tree metadata bounded to the groups present in the current model.
    for(const id of knownGroups)if(!groups.has(id)){knownGroups.delete(id);treeOpen.delete(id);}
  }
  function metric(label,value){const e=make('div',undefined,'metric');e.append(make('span',label),make('strong',String(value??'—')));return e;}
  function activeSnapshot(){
    const live=model.current.get(selected);if(!live)return null;
    return revisionChoice==='live'?live:model.records(selected).find(s=>String(s.revision)===revisionChoice)||live;
  }
  function renderDetail(){
    const live=model.current.get(selected),rev=$('revision'),json=$('json');
    if(!live){
      $('interface-title').textContent='Interface inspector';$('identity').textContent='Select an interface from the source tree.';
      $('interface-status').textContent='—';$('interface-status').dataset.state='';
      $('metadata').replaceChildren();rev.replaceChildren(new Option('Live','live'));rev.disabled=true;$('copy').disabled=true;
      $('history-note').textContent='Revision history is kept in this browser session only.';
      json.replaceChildren(make('p','No interface selected.','empty'));return;
    }
    const records=model.records(selected);
    if(revisionChoice!=='live'&&!records.some(s=>String(s.revision)===revisionChoice))revisionChoice='live';
    rev.replaceChildren(new Option('Live · '+live.revision,'live'));
    for(const s of [...records].reverse())rev.append(new Option('#'+s.revision+' · '+s.status,String(s.revision)));
    rev.value=revisionChoice;rev.disabled=false;$('copy').disabled=false;
    const s=activeSnapshot(),section=$('section').value,prior=[...records].reverse().find(x=>x.revision<s.revision&&x.generation===s.generation);
    $('interface-title').textContent=s.interfaceName;$('identity').textContent=s.identity.sourceId+' / '+s.identity.sessionId+' / '+s.identity.streamId;
    $('interface-status').textContent=s.status;$('interface-status').dataset.state=s.status;
    $('metadata').replaceChildren(metric('Revision',s.revision),metric('Generation',s.generation),metric('Sequence',s.sequence),metric('Data updated',s.dataUpdatedAt?new Date(s.dataUpdatedAt).toLocaleTimeString():'—'),metric('Observed',new Date(s.observedAt).toLocaleTimeString()));
    const compare=$('diff').checked;
    $('history-note').textContent=compare?(prior?'Comparing #'+s.revision+' against #'+prior.revision:'No earlier retained revision in this generation.'):'Showing '+records.length+' retained revisions · '+(revisionChoice==='live'?'following live updates':'pinned revision');
    json.replaceChildren();
    if(compare&&!prior){json.append(make('p','No comparison available.','empty'));return;}
    const result=rows(s[section],prior?.[section],compare,$('field-search').value);
    const fragment=document.createDocumentFragment();
    for(const row of result.rows.slice(0,1500)){
      const e=make('div',undefined,'json-row');e.dataset.kind=row.kind;
      e.append(make('span',row.path,'json-path'),make('span',compare?(row.kind==='added'?'+ '+row.value:row.kind==='removed'?'− '+row.old:row.old+' → '+row.value):row.value,'json-value'));fragment.append(e);
    }
    json.append(fragment);
    if(!result.rows.length)json.append(make('p',compare?'No matching changes.':'No matching fields.','empty'));
    if(result.truncated||result.rows.length>1500)json.append(make('p','Display limited. Copy JSON for the complete selected section.','empty'));
  }
  function render(){
    $('global-revision').textContent='Revision '+(model.ready?model.revision:'—');
    if(view==='inspector'){if(selected&&!model.current.has(selected))selected=null;renderTree();renderDetail();}
  }
  function renderCatalog(){
    const q=$('catalog-search').value.toLowerCase(),list=$('catalog-list');list.replaceChildren();
    for(const c of catalog.filter(c=>[c.interfaceName,c.module,c.dataset,c.description,...c.fields].some(x=>String(x).toLowerCase().includes(q)))){
      const e=make('article',undefined,'catalog-item'),h=make('header');
      const badge=make('span',c.enabled?'Enabled':'Disabled','pill');badge.dataset.state=c.enabled?'active':'';
      h.append(make('strong',c.interfaceName+' · v'+c.schemaVersion),badge);e.append(h,make('p',c.module+'/'+c.dataset+' · '+c.description,'muted'),make('p',c.fields.join(' · ')));list.append(e);
    }
    if(!list.children.length)list.append(make('p','No matching catalog entries.','empty'));
  }
  const sourceMessages={
    starting:'Service is starting.',
    disabled:'The cache source is disabled in configuration.',
    no_interfaces:'No authorized interface has an effective field policy.',
    unsupported_platform:'Automatic cache discovery is available on Windows only.',
    stopped:'The scanner has stopped.',
    awaiting_scan:'Waiting for the first scan.',
    scan_stale:'No completed scan in the last 10 seconds.',
    scan_degraded:'The latest scan reported filesystem or process errors.',
    waiting_for_client:'No running DreamSeeker process was discovered.',
    waiting_for_cache:'No compatible cache directory was found.',
    waiting_for_windows:'No matching TGUI HTML files were found.',
    compatible_windows:'At least one compatible file was identified.',
    unsupported_templates:'Matching files were found but their templates were not recognized.',
    skipped_windows:'Files were skipped by scanner checks.',
    awaiting_post:'No capture POST has reached the HTTP endpoint.',
    preflight_only:'Preflight traffic was observed, but no POST has arrived.',
    receiving:'The latest POST returned success.',
    rejected:'The latest POST returned a non-success status.',
    stale:'No POST has been received in the last 60 seconds.'
  };
  function clearSourceHealth(){
    for(const id of ['source-summary','source-metrics','source-http'])$(id).replaceChildren();
  }
  function statusCard(label,state){
    const e=make('article',undefined,'catalog-item'),h=make('header');
    const badge=make('span',state.replaceAll('_',' '),'pill');
    badge.dataset.state=['compatible_windows','receiving'].includes(state)?'active':
      ['scan_stale','scan_degraded','rejected','stale','unsupported_templates'].includes(state)?'error':'';
    h.append(make('strong',label),badge);e.append(h,make('p',sourceMessages[state]||state,'muted'));return e;
  }
  function renderSourceHealth(c){
    $('source-summary').replaceChildren(statusCard('Cache discovery',c.discoveryStatus),statusCard('HTTP traffic',c.trafficStatus));
    const s=c.lastScan;
    const time=v=>v?new Date(v).toLocaleTimeString():'—';
    $('source-metrics').replaceChildren(metric('Processes',s?.processes),metric('Cache directories',s?.cacheDirectories),
      metric('Candidate files',s?.candidateFiles),metric('Compatible files',s?.compatibleFiles),
      metric('Unsupported files',s?.unsupportedFiles),metric('Skipped files',s?.skippedFiles),
      metric('Latest scan errors',s?.errors),metric('Total file modifications',c.modifiedFiles),
      metric('Total scans',c.scans),metric('Latest scan',time(c.lastScanAt)),
      metric('Scan duration',s?s.durationMs.toFixed(2)+' ms':'—'),
      metric('POST requests',c.posts),metric('Preflights',c.preflights),metric('Successful POSTs',c.accepted),
      metric('Rejected POSTs',c.rejected),metric('Last POST status',c.lastPostStatus),
      metric('Last POST',time(c.lastPostAt)),metric('Last success',time(c.lastAcceptedAt)));
    const list=$('source-http');list.replaceChildren();
    for(const [name,count] of Object.entries(c.httpOutcomes).sort(([a],[b])=>a.localeCompare(b)))list.append(metric(name,count));
    if(!list.children.length)list.append(make('p','No HTTP outcomes recorded.','empty'));
  }
  let refreshPending=false;
  async function refreshView(){
    if(!controller||!model.ready||refreshPending||view==='inspector'||view==='settings'||view==='services'||view==='datasets')return;
    refreshPending=true;const my=runId,which=view,signal=controller.signal;
    try{
      if(which==='catalog'){
        const data=await get('/api/v1/catalog',signal);
        if(my===runId&&model.ready){catalog=data;renderCatalog();}
      }else if(which==='sources'){
        const data=await get('/api/v1/source-health',signal);
        if(my===runId&&model.ready)renderSourceHealth(data);
      }else{
        const d=await get('/api/v1/diagnostics',signal);
        if(my===runId&&model.ready){
          const i=d.ingestion,s=d.state;
          $('metrics').replaceChildren(metric('Streams',s.streams),metric('Subscribers',s.subscribers),metric('Queue',i.queued+' / '+i.capacity),metric('Processed',i.completed),metric('Busy',i.busy),metric('Faults',i.faulted),metric('Mean processing',i.meanProcessingMs.toFixed(3)+' ms'));
          $('diagnostics-json').textContent=JSON.stringify(d,null,2);
        }
      }
    }catch(e){if(my===runId&&!signal.aborted)error('Diagnostics/catalog: '+e.message);}
    finally{refreshPending=false;}
  }
  $('connect').addEventListener('click',connect);$('disconnect').addEventListener('click',stop);
  $('key').addEventListener('keydown',e=>{if(e.key==='Enter'&&!controller)connect();});
  for(const id of ['search','field-search','show-closed','section','diff'])$(id).addEventListener('input',schedule);
  $('revision').addEventListener('change',()=>{revisionChoice=$('revision').value;schedule();});
  $('copy').addEventListener('click',async()=>{
    const s=activeSnapshot();if(!s)return;
    try{await navigator.clipboard.writeText(JSON.stringify(s[$('section').value],null,2));$('copy').textContent='Copied';setTimeout(()=>$('copy').textContent='Copy JSON',1200);}
    catch{error('Clipboard is unavailable in this browser.');}
  });
  document.querySelectorAll('[data-view]').forEach(button=>button.addEventListener('click',()=>{
    view=button.dataset.view;
    if(view==='datasets'&&model.ready)window.DatasetInspector.start(request);else window.DatasetInspector.stop();
    document.querySelectorAll('[data-view]').forEach(b=>b.setAttribute('aria-pressed',String(b===button)));
    for(const name of ['inspector','datasets','catalog','sources','diagnostics','services','settings'])$(name).hidden=name!==view;
    schedule();refreshView();
  }));
  $('catalog-search').addEventListener('input',renderCatalog);
  $('catalog-refresh').addEventListener('click',refreshView);$('sources-refresh').addEventListener('click',refreshView);$('diagnostics-refresh').addEventListener('click',refreshView);
  setInterval(()=>{if(view==='diagnostics'||view==='sources')refreshView();},3000);
  window.addEventListener('pagehide',stop);
  render();
})();
