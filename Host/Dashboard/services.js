(function(){
  'use strict';
  const $=id=>document.getElementById(id);
  const descriptions={
    GpsTrackerUltimateV1:'Карта, приёмники GPS и теленаука',
    ArcadeScienceBM:'Аркадные игры и задачи с проводами',
    AutoChemMaster:'Автохимия и планирование синтеза · тестовый канал'
  };
  const operations={start:'Запуск',stop:'Остановка',install:'Установка',check:'Проверка'};
  let key='',busy=false,generation=0,rows=[],initialCheck=false;
  const versionErrors=new Map();
  const selected=new Set();
  const message=s=>$('services-message').textContent=s;
  function lock(){
    generation++;key='';rows=[];selected.clear();versionErrors.clear();busy=false;initialCheck=false;
    $('services-key').value='';$('services-editor').hidden=true;$('services-list').replaceChildren();
    $('services-lock').disabled=true;$('services-load').textContent='Открыть приложения';
    message('Введите AdminKey из файла keys.txt управляемой установки Windows.');
  }
  async function request(path='',method='GET'){
    const my=generation;
    const response=await fetch('/api/v1/admin/services'+path,{method,headers:{Authorization:'Bearer '+key},cache:'no-store',credentials:'omit'});
    if(my!==generation)throw Error('Сеанс закрыт.');
    if(response.status===401||response.status===403){lock();message('Доступ запрещён. Проверьте ключ администратора.');throw Error('HTTP '+response.status);}
    if(response.status===404){lock();message('Запустите Интерцептор в управляемом режиме Windows.');throw Error('HTTP 404');}
    let data;try{data=await response.json();}catch{throw Error('HTTP '+response.status);}
    if(!response.ok)throw Error(data.error||data.detail||'HTTP '+response.status);
    return data;
  }
  function button(label,fn,disabled){
    const b=document.createElement('button');b.textContent=label;b.disabled=disabled||busy;
    b.addEventListener('click',fn);return b;
  }
  function render(){
    $('services-check-all').disabled=busy;$('services-update-all').disabled=busy;
    const list=$('services-list');list.replaceChildren();
    for(const s of rows){
      const card=document.createElement('article');card.className='catalog-item';
      const header=document.createElement('div');header.className='detail-head';
      const title=document.createElement('h3');title.textContent=s.id==='GpsTrackerUltimateV1'?'GpsTrackerUltimate':s.id;
      const state=document.createElement('span');state.className='pill';state.textContent=s.state==='notInstalled'?'Не установлено':s.state==='running'?'Запущено':'Остановлено';
      state.dataset.state=s.state==='running'?'active':'';header.append(title,state);
      const desc=document.createElement('p');desc.className='muted';desc.textContent=descriptions[s.id]||'';
      const ver=document.createElement('p');ver.textContent='На диске '+(s.installedVersion||'—')+' · Доступно '+(s.availableVersion||(versionErrors.has(s.id)?'не удалось проверить':'ещё не проверено'))+(s.actionAccess?' · Действия разрешены':'');
      const issue=document.createElement('p');issue.className='muted';issue.textContent=versionErrors.get(s.id)||'';issue.hidden=!versionErrors.has(s.id);
      const controls=document.createElement('div');controls.className='toolbar';
      controls.append(button('Проверить',()=>operate(s,'check'),false));
      controls.append(button(s.installedVersion?'Обновить':'Установить',()=>operate(s,'install'),s.state==='running'));
      if(s.state==='running'){
        controls.append(button('Остановить',()=>operate(s,'stop'),false));
        if(s.webUrl){const a=document.createElement('a');a.textContent='Открыть интерфейс';a.href='http://127.0.0.1:5092/';a.target='_blank';a.rel='noopener noreferrer';controls.append(a);}
      }else if(s.installedVersion){
        const label=document.createElement('label');label.className='check';const check=document.createElement('input');
        check.type='checkbox';check.checked=s.actionsEnabled&&selected.has(s.id);check.disabled=busy||!s.actionsEnabled;
        check.addEventListener('change',()=>{if(check.checked)selected.add(s.id);else selected.delete(s.id);});
        label.append(check,document.createTextNode(s.actionsEnabled?'Разрешить действия':'Канал действий отключён'));controls.append(label,button('Запустить',()=>operate(s,'start'),false));
      }
      card.append(header,desc,ver,issue,controls);list.append(card);
    }
    $('services-editor').hidden=false;$('services-lock').disabled=false;$('services-load').textContent='Перечитать';
  }
  async function reload(silent=false){
    if(!key||busy)return;
    const my=generation;busy=true;let loaded=false;
    try{const data=await request();if(my!==generation)return;rows=data;loaded=true;if(!silent)message('Список приложений загружен.');}
    catch(e){if(my===generation)message(e.message);}
    finally{if(my===generation){busy=false;if(key)render();}}
    // Opening the service manager must discover available releases. Only check
    // missing versions once per unlock, not on the five-second status poll.
    if(loaded&&!silent&&my===generation&&key&&!initialCheck){
      initialCheck=true;
      if(rows.some(s=>!s.availableVersion))await all('check',true);
    }
  }
  async function operate(s,op){
    if(!key||busy)return;
    const actions=op==='start'&&s.actionsEnabled&&selected.has(s.id);
    if(op==='install'&&!confirm('Скачать и установить проверенный выпуск '+s.id+' из GitHub?'))return;
    if(actions&&!confirm('Разрешить приложению использовать ключ действий? Убедитесь, что у вас есть разрешение сервера.'))return;
    if(op==='stop'&&!confirm('Остановить '+s.id+'? Текущая операция может прерваться.'))return;
    const my=generation;busy=true;render();message(operations[op]+' · '+s.id+'…');
    try{
      const data=await request('/'+encodeURIComponent(s.id)+'/'+op+'?actions='+actions,'POST');
      if(my!==generation)return;
      rows=rows.map(x=>x.id===data.id?data:x);if(op==='check'||op==='install')versionErrors.delete(s.id);selected.delete(s.id);message('Готово · '+s.id);
    }catch(e){if(my===generation){if(op==='check'||op==='install')versionErrors.set(s.id,e.message);message(e.message);}}
    finally{if(my===generation){busy=false;if(key)render();}}
  }
  async function all(op,automatic=false){
    if(!key||busy)return;
    if(op==='install'&&!confirm('Установить или обновить все остановленные приложения из GitHub? Работающие программы будут пропущены.'))return;
    const my=generation;busy=true;render();let failed=[];
    try{
      for(const s of rows.slice()){
        if(my!==generation)return;
        if(op==='install'&&s.state==='running')continue;
        if(automatic&&s.availableVersion)continue;
        message(operations[op]+' · '+s.id+'…');
        try{const data=await request('/'+encodeURIComponent(s.id)+'/'+op,'POST');if(my!==generation)return;rows=rows.map(x=>x.id===data.id?data:x);versionErrors.delete(s.id);render();}
        catch(e){if(my!==generation)return;versionErrors.set(s.id,e.message);failed.push(s.id+': '+e.message);render();}
      }
      if(my===generation)message(failed.length?failed.join(' · '):op==='check'?'Проверка версий завершена.':'Готово. Запущенные приложения не обновлялись.');
    }finally{if(my===generation){busy=false;if(key)render();}}
  }
  $('services-key').addEventListener('keydown',e=>{if(e.key==='Enter')$('services-load').click();});
  $('services-load').addEventListener('click',()=>{const supplied=$('services-key').value.trim();if(supplied){key=supplied;$('services-key').value='';generation++;busy=false;initialCheck=false;versionErrors.clear();}if(key)reload();else message('Введите ключ администратора.');});
  $('services-lock').addEventListener('click',lock);$('disconnect').addEventListener('click',lock);
  $('services-check-all').addEventListener('click',()=>all('check'));$('services-update-all').addEventListener('click',()=>all('install'));
  window.addEventListener('pagehide',lock);
  setInterval(()=>{if(key&&!busy&&!$('services').hidden)reload(true);},5000);
  lock();
})();

