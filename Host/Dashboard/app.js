(function(){
  'use strict';
  const {StateModel,identity,rows,SseParser}=window.InspectorModel;
  const $=id=>document.getElementById(id);
  const model=new StateModel();
  let selected=null,key='',controller=null,runId=0,view='overview',catalog=[],scheduled=false;
  let revisionChoice='live',treeSignature='',treeOpen=new Set(),knownGroups=new Set();
  const stateName=s=>({active:'Открыт',closed:'Закрыт',suspended:'Приостановлен',desynchronized:'Рассинхронизация'})[s]||s;
  const status=(label,state)=>{$('connection').textContent=label;$('connection').dataset.state=state;};
  const error=text=>{$('error').hidden=!text;$('error').textContent=text||'';};
  const make=(tag,text,cls)=>{const e=document.createElement(tag);if(text!==undefined)e.textContent=text;if(cls)e.className=cls;return e;};
  function request(path,signal){return fetch(path,{headers:{Authorization:'Bearer '+key},cache:'no-store',signal,credentials:'omit'});}
  async function get(path,signal){
    const r=await request(path,signal);if(!r.ok)throw Error('HTTP '+r.status);return r.json();
  }
  function schedule(){if(!scheduled){scheduled=true;requestAnimationFrame(()=>{scheduled=false;render();});}}
  let capabilities=null;
  const replay=!!document.querySelector('.replay-banner');
  const managed=document.body.dataset.managed==='1',hasTools=document.body.dataset.tools==='1';
  if(!managed)$('read-hint').textContent='Используйте ключ чтения, указанный при запуске службы (Interceptor__ReadKey).';
  if(!hasTools&&!replay){
    $('profile-guide').querySelector('h2').textContent='Подключение приложений';
    $('profile-guide').querySelector('p').textContent='В приложении укажите адрес службы и ключ чтения. Для сохранения общего профиля запустите Интерцептор в управляемом режиме Windows.';
    $('profile-guide').querySelector('button').hidden=true;
  }
  $('endpoint').textContent=$('connected-address').textContent=location.origin;
  const toolsHint=$('tools-hint').textContent;
  function setControls(){
    const connected=!!controller,admin=view==='settings'||view==='services',home=view==='overview';
    $('connect').disabled=connected;$('disconnect').hidden=!connected;$('key').disabled=connected;
    $('auth').hidden=connected||admin;
    $('intro').hidden=admin||(!home&&connected);
    $('live-summary').hidden=!home||!connected;
    $('profile-guide').hidden=!home||replay;
    $('global-revision').hidden=!model.ready;
    for(const id of ['catalog-refresh','sources-refresh','diagnostics-refresh'])$(id).disabled=!model.ready;
  }
  async function loadCapabilities(id,signal){
    try{
      const data=await get('/api/v1/capabilities',signal);
      if(id===runId&&model.ready){capabilities=data;schedule();}
    }catch{if(id===runId&&!signal.aborted)error('Не удалось получить список разрешённых интерфейсов.');}
  }
  let overviewState='';
  function renderOverview(){
    const active=[...model.current.values()].filter(s=>s.status==='active');
    const names=new Set(active.map(s=>s.interfaceName));
    const signature=JSON.stringify([active.length,[...names],capabilities,model.ready]);
    if(signature===overviewState)return;
    overviewState=signature;
    const allowed=capabilities?.allowedInterfaces;
    $('overview-metrics').replaceChildren(
      metric('Открыто окон',model.ready?active.length:'—'),
      metric('Разрешено интерфейсов',allowed?.length),
      metric('Канал действий',!capabilities?'—':capabilities.actionsEnabled?'Включён':'Отключён'));
    for(const card of document.querySelectorAll('[data-tool]')){
      let enabled=0,count=0;
      for(const button of card.querySelectorAll('[data-interface-name]')){
        const name=button.dataset.interfaceName;
        const live=names.has(name),configured=allowed?.includes(name);
        enabled+=Number(!!configured);count+=Number(live);
        button.dataset.state=live?'active':configured?'enabled':'';
        button.title=live?'Открыть в инспекторе':configured?'Разрешён. Найти в инспекторе':'Найти в инспекторе';
      }
      const badge=card.querySelector('.pill');
      badge.dataset.state=count?'active':enabled?'enabled':'';
      badge.textContent=count?'Открыто · '+count:enabled?'Ждём окно':allowed?'Не включено':'Нет данных';
    }
    $('tools-hint').textContent=!model.ready?toolsHint:replay?'Данные из записи. Живые действия недоступны.':!managed?
      'Выберите интерфейс для просмотра данных. Список разрешённых интерфейсов задаётся при запуске службы.':
      'Выберите интерфейс для просмотра данных. Если его нет в списке разрешённых, откройте «Настройки».';
  }
  function stop(){
    ++runId;controller?.abort();controller=null;key='';$('key').value='';model.clear();
    selected=null;revisionChoice='live';catalog=[];treeOpen.clear();knownGroups.clear();treeSignature='';
    $('metrics').replaceChildren();$('diagnostics-json').textContent='';$('catalog-list').replaceChildren();clearSourceHealth();window.DatasetInspector.stop();
    capabilities=null;setControls();status('Нет подключения','');error('');schedule();
  }
  function sleep(ms,signal){
    return new Promise(resolve=>{
      if(signal.aborted){resolve();return;}
      const done=()=>{clearTimeout(timer);signal.removeEventListener('abort',done);resolve();};
      const timer=setTimeout(done,ms);signal.addEventListener('abort',done,{once:true});
    });
  }
  async function connect(){
    const supplied=$('key').value.trim();if(!supplied){error('Введите ключ чтения ReadKey.');return;}
    stop();key=supplied;const my=++runId;controller=new AbortController();const signal=controller.signal;
    setControls();status('Подключение…','');let delay=250;
    while(my===runId&&!signal.aborted){
      try{
        const r=await request('/api/v1/state-feed',signal);
        if(my!==runId)return;
        if(r.status===401||r.status===403){stop();error('Доступ запрещён. Проверьте ключ чтения ReadKey.');return;}
        if(!r.ok||!r.body)throw Error('Поток данных · HTTP '+r.status);
        if(!r.headers.get('content-type')?.includes('text/event-stream'))throw Error('Неожиданный ответ службы');
        status('Синхронизация…','');
        const reader=r.body.getReader(),decoder=new TextDecoder();
        const parser=new SseParser(frame=>{
          if(my!==runId)return;
          if(frame.kind==='reset'){revisionChoice='live';selected=null;}
          model.apply(frame);
          if(frame.kind==='ready'){status('Подключено','connected');error('');delay=250;loadCapabilities(my,signal);if(view==='datasets')window.DatasetInspector.start(request);else if(view!=='inspector')refreshView();}
          schedule();
        });
        try{
          while(my===runId){
            const part=await reader.read();if(part.done)break;
            parser.push(decoder.decode(part.value,{stream:true}));
          }
        }finally{await reader.cancel().catch(()=>{});reader.releaseLock();}
        if(my!==runId)return;
        throw Error('Поток прерван');
      }catch(e){
        if(my!==runId||signal.aborted)return;
        model.clear();selected=null;revisionChoice='live';catalog=[];
        $('metrics').replaceChildren();$('diagnostics-json').textContent='';$('catalog-list').replaceChildren();clearSourceHealth();window.DatasetInspector.stop();
        capabilities=null;status('Переподключение…','error');error('Нет связи со службой. Повторяем подключение автоматически.');schedule();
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
    if(selected&&!items.some(s=>identity(s)===selected)){selected=null;revisionChoice='live';}
    if(!selected&&items.length===1)selected=identity(items[0]);
    $('count').textContent=String(items.length);
    const signature=JSON.stringify([selected,model.ready,items.map(s=>[identity(s),s.interfaceName,s.windowKey,s.status])]);
    if(signature===treeSignature)return;treeSignature=signature;
    const tree=$('tree');tree.replaceChildren();
    if(!items.length){tree.append(make('p',model.ready?'Нет подходящих окон. Откройте разрешённый интерфейс или проверьте фильтр.':'Подключитесь к службе.','empty'));return;}
    const groups=new Map();
    for(const s of items){
      const source=s.identity.sourceId,session=s.identity.sessionId;
      const sourceKey=JSON.stringify([source]),sessionKey=JSON.stringify([source,session]);
      if(!groups.has(sourceKey))groups.set(sourceKey,group(tree,source,sourceKey));
      if(!groups.has(sessionKey))groups.set(sessionKey,group(groups.get(sourceKey),session,sessionKey));
      const id=identity(s),b=make('button');b.type='button';b.setAttribute('aria-current',String(id===selected));
      const label=make('span',s.interfaceName);label.append(make('br'),make('small',s.windowKey));
      const badge=make('span',stateName(s.status),'pill');badge.dataset.state=s.status;b.append(label,badge);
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
      $('interface-title').textContent='Инспектор';$('identity').textContent='Выберите интерфейс в списке.';
      $('interface-status').textContent='—';$('interface-status').dataset.state='';
      $('metadata').replaceChildren();rev.replaceChildren(new Option('Текущая','live'));rev.disabled=true;$('copy').disabled=true;
      $('history-note').textContent='История версий доступна только в текущем сеансе.';
      json.replaceChildren(make('p','Нет выбранного интерфейса.','empty'));return;
    }
    const records=model.records(selected);
    if(revisionChoice!=='live'&&!records.some(s=>String(s.revision)===revisionChoice))revisionChoice='live';
    rev.replaceChildren(new Option('Текущая · '+live.revision,'live'));
    for(const s of [...records].reverse())rev.append(new Option('#'+s.revision+' · '+stateName(s.status),String(s.revision)));
    rev.value=revisionChoice;rev.disabled=false;$('copy').disabled=false;
    const s=activeSnapshot(),section=$('section').value,prior=[...records].reverse().find(x=>x.revision<s.revision&&x.generation===s.generation);
    $('interface-title').textContent=s.interfaceName;$('identity').textContent=s.identity.sourceId+' / '+s.identity.sessionId+' / '+s.identity.streamId;
    $('interface-status').textContent=stateName(s.status);$('interface-status').dataset.state=s.status;
    $('metadata').replaceChildren(metric('Версия',s.revision),metric('Поколение',s.generation),metric('Событие',s.sequence),metric('Обновление',s.dataUpdatedAt?new Date(s.dataUpdatedAt).toLocaleTimeString():'—'),metric('Получено',new Date(s.observedAt).toLocaleTimeString()));
    const compare=$('diff').checked;
    $('history-note').textContent=compare?(prior?'Сравнение #'+s.revision+' и #'+prior.revision:'Нет предыдущей версии в этом поколении.'):'Версий в истории · '+records.length+' · '+(revisionChoice==='live'?'идёт обновление':'версия закреплена');
    json.replaceChildren();
    if(compare&&!prior){json.append(make('p','Недостаточно данных для сравнения.','empty'));return;}
    const result=rows(s[section],prior?.[section],compare,$('field-search').value);
    const fragment=document.createDocumentFragment();
    for(const row of result.rows.slice(0,1500)){
      const e=make('div',undefined,'json-row');e.dataset.kind=row.kind;
      e.append(make('span',row.path,'json-path'),make('span',compare?(row.kind==='added'?'+ '+row.value:row.kind==='removed'?'− '+row.old:row.old+' → '+row.value):row.value,'json-value'));fragment.append(e);
    }
    json.append(fragment);
    if(!result.rows.length)json.append(make('p',compare?'Изменений не найдено.':'Поля не найдены.','empty'));
    if(result.truncated||result.rows.length>1500)json.append(make('p','Показана часть полей. Скопируйте JSON для просмотра всего раздела.','empty'));
  }
  function render(){
    setControls();
    $('global-revision').textContent='Версия '+model.revision;
    if(view==='overview')renderOverview();
    if(view==='inspector'){if(selected&&!model.current.has(selected))selected=null;renderTree();renderDetail();}
  }
  const datasetTitles={
    scan:'Состояние атмосферы',alerts:'Атмосферные тревоги',dispenser:'Реагенты, дозировка, ёмкость, хранилище, энергия и pH',
    power:'Питание электросети',supermatter:'Показатели суперматерии',tetris:'Поле и состояние игры',
    'problem-computer':'Задачи терминала',gps:'Приёмник и видимые сигналы GPS',manifest:'Состав экипажа',
    techweb:'Сеть исследований',servers:'Серверы исследований',experimentor:'Экспериментатор',telescience:'Консоль телепада'
  };
  function renderCatalog(){
    const q=$('catalog-search').value.toLowerCase(),list=$('catalog-list');list.replaceChildren();
    for(const c of catalog.filter(c=>[c.interfaceName,c.module,c.dataset,c.description,datasetTitles[c.dataset],...c.fields].some(x=>String(x).toLowerCase().includes(q)))){
      const e=make('article',undefined,'catalog-item'),h=make('header');
      const badge=make('span',c.enabled?'Включён':'Отключён','pill');badge.dataset.state=c.enabled?'active':'';
      h.append(make('strong',c.interfaceName+' · v'+c.schemaVersion),badge);e.append(h,make('p',c.module+'/'+c.dataset+' · '+(datasetTitles[c.dataset]||c.description),'muted'),make('p',c.fields.join(' · ')));list.append(e);
    }
    if(!list.children.length)list.append(make('p','Ничего не найдено.','empty'));
  }
  const sourceMessages={
    starting:'Служба запускается.',
    disabled:'Источник отключён в настройках.',
    no_interfaces:'Нет разрешённых интерфейсов с доступными полями.',
    unsupported_platform:'Автопоиск файлов доступен только в Windows.',
    stopped:'Сканирование остановлено.',
    awaiting_scan:'Ожидание первой проверки.',
    scan_stale:'Нет завершённых проверок за последние 10 секунд.',
    scan_degraded:'При последней проверке возникли ошибки файловой системы или процессов.',
    waiting_for_client:'Запустите DreamSeeker.',
    waiting_for_cache:'Совместимая папка кэша не найдена.',
    waiting_for_windows:'Не найдены HTML-файлы TGUI.',
    compatible_windows:'Найдены совместимые файлы.',
    unsupported_templates:'Шаблоны найденных файлов не распознаны.',
    skipped_windows:'Файлы пропущены при проверке.',
    awaiting_post:'Служба ещё не получила запросы POST.',
    preflight_only:'Предварительные запросы есть, но POST ещё не поступали.',
    receiving:'Последний запрос успешно обработан.',
    rejected:'Последний запрос завершился с ошибкой.',
    stale:'Нет запросов POST за последнюю минуту.'
  };
  function clearSourceHealth(){
    for(const id of ['source-summary','source-metrics','source-http'])$(id).replaceChildren();
  }
  function statusCard(label,state){
    const e=make('article',undefined,'catalog-item'),h=make('header');
    const badge=make('span','','pill');
    badge.dataset.state=['compatible_windows','receiving'].includes(state)?'active':
      ['scan_stale','scan_degraded','rejected','stale','unsupported_templates'].includes(state)?'error':'';
    badge.textContent=badge.dataset.state==='active'?'Работает':badge.dataset.state==='error'?'Проверьте':
      ['disabled','stopped','unsupported_platform'].includes(state)?'Отключено':'Ожидание';
    badge.title=state;
    h.append(make('strong',label),badge);e.append(h,make('p',sourceMessages[state]||state,'muted'));return e;
  }
  function renderSourceHealth(c){
    $('source-summary').replaceChildren(statusCard('Поиск кэша',c.discoveryStatus),statusCard('Запросы HTTP',c.trafficStatus));
    const s=c.lastScan;
    const time=v=>v?new Date(v).toLocaleTimeString():'—';
    $('source-metrics').replaceChildren(metric('Процессы',s?.processes),metric('Папки кэша',s?.cacheDirectories),
      metric('Найдено файлов',s?.candidateFiles),metric('Совместимы',s?.compatibleFiles),
      metric('Не поддерживаются',s?.unsupportedFiles),metric('Пропущено',s?.skippedFiles),
      metric('Последние ошибки',s?.errors),metric('Изменено файлов',c.modifiedFiles),
      metric('Проверок',c.scans),metric('Последняя проверка',time(c.lastScanAt)),
      metric('Длительность',s?s.durationMs.toFixed(2)+' мс':'—'),
      metric('Запросы POST',c.posts),metric('Проверки CORS',c.preflights),metric('Успешные POST',c.accepted),
      metric('Отклонённые POST',c.rejected),metric('Код ответа',c.lastPostStatus),
      metric('Последний POST',time(c.lastPostAt)),metric('Последний успех',time(c.lastAcceptedAt)));
    const list=$('source-http');list.replaceChildren();
    for(const [name,count] of Object.entries(c.httpOutcomes).sort(([a],[b])=>a.localeCompare(b)))list.append(metric(name,count));
    if(!list.children.length)list.append(make('p','Ответов ещё нет.','empty'));
  }
  let refreshPending=null;
  async function refreshView(){
    if(!controller||!model.ready||refreshPending===view||view==='overview'||view==='inspector'||view==='settings'||view==='services'||view==='datasets')return;
    refreshPending=view;const my=runId,which=view,signal=controller.signal;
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
          $('metrics').replaceChildren(metric('Потоки',s.streams),metric('Подписчики',s.subscribers),metric('Очередь',i.queued+' / '+i.capacity),metric('Обработано',i.completed),metric('Занято',i.busy),metric('Ошибок',i.faulted),metric('Среднее время',i.meanProcessingMs.toFixed(3)+' мс'));
          $('diagnostics-json').textContent=JSON.stringify(d,null,2);
        }
      }
    }catch(e){if(my===runId&&!signal.aborted)error('Не удалось обновить данные. '+e.message);}
    finally{if(refreshPending===which)refreshPending=null;}
  }
  $('connect').addEventListener('click',connect);$('disconnect').addEventListener('click',stop);
  $('key').addEventListener('keydown',e=>{if(e.key==='Enter'&&!controller)connect();});
  for(const id of ['search','field-search','show-closed','section','diff'])$(id).addEventListener('input',schedule);
  $('revision').addEventListener('change',()=>{revisionChoice=$('revision').value;schedule();});
  $('copy').addEventListener('click',async()=>{
    const s=activeSnapshot();if(!s)return;
    try{await navigator.clipboard.writeText(JSON.stringify(s[$('section').value],null,2));$('copy').textContent='Готово';setTimeout(()=>$('copy').textContent='Скопировать JSON',1200);}
    catch{error('Буфер обмена недоступен в этом браузере.');}
  });
  document.querySelectorAll('[data-view]').forEach(button=>button.addEventListener('click',()=>{
    view=button.dataset.view;
    if(view==='datasets'&&model.ready)window.DatasetInspector.start(request);else window.DatasetInspector.stop();
    document.querySelectorAll('[data-view]').forEach(b=>b.setAttribute('aria-pressed',String(b===button)));
    for(const name of ['overview','inspector','datasets','catalog','sources','diagnostics','services','settings'])$(name).hidden=name!==view;
    if(view==='settings'&&$('settings-editor').hidden)$('admin-key').focus();
    if(view==='services'&&$('services-editor').hidden)$('services-key').focus();
    setControls();schedule();refreshView();
  }));
  for(const button of document.querySelectorAll('[data-jump]'))
    button.addEventListener('click',()=>document.querySelector('[data-view="'+button.dataset.jump+'"]').click());
  for(const button of document.querySelectorAll('[data-interface-name]'))
    button.addEventListener('click',()=>{
      $('search').value=button.dataset.interfaceName;
      $('show-closed').checked=false;
      revisionChoice='live';
      const matches=[...model.current.values()].filter(s=>s.interfaceName===button.dataset.interfaceName&&s.status==='active');
      selected=matches.length===1?identity(matches[0]):null;
      document.querySelector('[data-view="inspector"]').click();
    });
  if(!managed)document.querySelector('[data-view="settings"]').hidden=true;
  if(!hasTools)for(const button of document.querySelectorAll('[data-view="services"],[data-jump="services"]'))button.hidden=true;
  if(managed&&location.hash==='#settings')document.querySelector('[data-view="settings"]').click();
  $('catalog-search').addEventListener('input',renderCatalog);
  $('catalog-refresh').addEventListener('click',refreshView);$('sources-refresh').addEventListener('click',refreshView);$('diagnostics-refresh').addEventListener('click',refreshView);
  setInterval(()=>{if(view==='diagnostics'||view==='sources')refreshView();},3000);
  window.addEventListener('pagehide',stop);
  render();
})();
