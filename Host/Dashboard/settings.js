(function(){
  'use strict';
  function moduleGroups(modules,settings){
    const authorized=new Set(settings.authorizedInterfaces),enabled=new Set(settings.enabledInterfaces);
    return modules.map(m=>{
      const names=[...new Set(m.datasets.flatMap(d=>d.interfaces))].sort();
      const allowed=names.filter(n=>authorized.has(n));
      const selected=allowed.filter(n=>enabled.has(n));
      return {id:m.id,description:m.description,names,allowed,selected};
    });
  }
  function newlyAuthorized(selected,authorized){
    const allowed=new Set(authorized);
    return [...new Set(selected)].filter(name=>!allowed.has(name)).sort();
  }
  if(typeof module==='object'&&module.exports){module.exports={moduleGroups,newlyAuthorized};return;}
  const $=id=>document.getElementById(id);
  const moduleTitles={
    atmospherics:['Атмосфера','Анализ среды и атмосферные тревоги'],
    chemistry:['Химия','Диспенсер и состав реагентов для AutoChemMaster'],
    engineering:['Инженерия','Электросеть и суперматерия'],
    games:['Игры','Аркадные игры и задания терминала для ArcadeScienceBM'],
    navigation:['Навигация','Координаты и сигналы для GpsTrackerUltimate'],
    personnel:['Персонал','Список экипажа'],
    research:['Исследования','Технологии, исследовательские серверы и теленаука для GpsTrackerUltimate']
  };
  let key='',revision=null,active=null,controller=null,serial=0,modules=[],authorized=[];
  let profileExists=false;
  const message=text=>$('settings-message').textContent=text;
  function lock(){
    ++serial;controller?.abort();controller=null;key='';revision=null;active=null;modules=[];authorized=[];
    $('admin-key').value='';$('settings-editor').hidden=true;$('settings-interfaces').replaceChildren();
    $('settings-active').textContent='';$('settings-save').disabled=true;
    $('settings-lock').disabled=true;$('settings-load').textContent='Открыть настройки';
    $('profile-actions').checked=false;$('profile-status').textContent='';$('profile').hidden=true;profileExists=false;
    message('Введите ключ администратора для настройки приложений и модулей.');
  }
  async function exportProfile(){
    if(!key||!active||$('profile').hidden)return;
    const actions=active.actionsEnabled&&$('profile-actions').checked;
    if(profileExists&&!window.confirm('Заменить текущий профиль BM Tools для этого пользователя Windows? '+(actions?'Будет добавлен ключ действий.':'Новый профиль будет доступен только для чтения.')))return;
    const my=serial,button=$('profile-save'),status=$('profile-status');
    button.disabled=true;status.textContent='Сохранение…';
    try{
      const response=await fetch('/api/v1/admin/profile?actions='+actions+'&replace='+profileExists,{
        method:'POST',headers:{Authorization:'Bearer '+key},cache:'no-store',credentials:'omit',signal:controller.signal});
      if(my!==serial)return;
      if(response.status===401||response.status===403){lock();message('Доступ запрещён. Проверьте ключ администратора.');return;}
      if(response.status===409){profileExists=true;status.textContent='Профиль уже существует. Нажмите ещё раз, чтобы подтвердить замену.';return;}
      if(response.status!==204){status.textContent='Не удалось сохранить профиль. Проверьте доступ к папке пользователя Windows.';return;}
      profileExists=true;
      status.textContent='Профиль сохранён '+(actions?'с ключом действий.':'для чтения.')+' Выберите «Из Интерцептора» в приложении.';
    }catch(e){if(my===serial)status.textContent='Нет связи со службой. Проверьте подключение.';}
    finally{if(my===serial)button.disabled=false;}
  }
  async function request(method,body){
    const my=++serial;controller?.abort();controller=new AbortController();
    const response=await fetch('/api/v1/admin/settings',{method,headers:{
      Authorization:'Bearer '+key,...(body?{'Content-Type':'application/json'}:{})},
      body:body?JSON.stringify(body):undefined,signal:controller.signal,cache:'no-store',credentials:'omit'});
    if(my!==serial)return null;
    if(response.status===401||response.status===403){lock();throw Error('Доступ запрещён. Проверьте ключ администратора.');}
    if(response.status===404){lock();throw Error('Для управления настройками запустите службу из установленного пакета Windows.');}
    const data=await response.json();
    if(my!==serial)return null;
    if(!response.ok&&response.status!==409&&response.status!==400)throw Error('HTTP '+response.status);
    return {status:response.status,data};
  }
  function show(document, running){
    revision=document.revision;active=running;
    const s=document.settings;authorized=s.authorizedInterfaces.slice();
    $('settings-port').value=s.port;$('settings-enabled').checked=s.cacheEnabled;
    const list=$('settings-interfaces');list.replaceChildren();
    const doc=window.document;
    const runningNames=new Set(running.enabledInterfaces);
    for(const group of moduleGroups(modules,s)){
      const card=doc.createElement('section'),header=doc.createElement('div'),label=doc.createElement('label');
      const toggle=doc.createElement('input'),state=doc.createElement('span'),description=doc.createElement('p'),body=doc.createElement('div');
      card.className='module-setting';header.className='module-setting-head';label.className='check';state.className='muted';
      const [title,subtitle]=moduleTitles[group.id]||[group.id,group.description];
      toggle.type='checkbox';toggle.disabled=group.names.length===0;toggle.setAttribute('aria-label','Включить модуль '+title);
      label.append(toggle,doc.createTextNode(title));header.append(label,state);
      description.className='muted';description.textContent=subtitle;body.className='module-interfaces';
      const inputs=[];
      for(const name of group.names){
        const row=doc.createElement('label'),input=doc.createElement('input'),note=doc.createElement('small');
        row.className='check';input.type='checkbox';input.value=name;input.dataset.interface='true';
        input.checked=group.selected.includes(name);
        note.className='muted';note.textContent=!group.allowed.includes(name)?'Нужно разрешение':runningNames.has(name)?'Включён':'Отключён';
        row.append(input,doc.createTextNode(name),note);body.append(row);
        inputs.push(input);
        input.addEventListener('change',refresh);
      }
      function refresh(){
        const count=inputs.filter(x=>x.checked).length;
        toggle.checked=inputs.length>0&&count===inputs.length;
        toggle.indeterminate=count>0&&count<inputs.length;
        state.textContent=count+' / '+inputs.length+' выбрано · активно '+group.names.filter(n=>runningNames.has(n)).length;
      }
      toggle.addEventListener('change',()=>{for(const input of inputs)input.checked=toggle.checked;refresh();});
      refresh();card.append(header,description,body);list.append(card);
    }
    const summary=$('settings-active');summary.replaceChildren();
    for(const [name,value] of [
      ['Адрес','http://127.0.0.1:'+running.port],
      ['Чтение DreamSeeker',running.cacheEnabled?'Включено':'Выключено'],
      ['Канал действий',running.actionsEnabled?'Включён':'Выключен'],
      ['Активные интерфейсы',running.enabledInterfaces.join(', ')||'Нет'],
      ['Разрешённые интерфейсы',running.authorizedInterfaces.join(', ')||'Нет']]){
      const row=doc.createElement('div'),label=doc.createElement('span'),text=doc.createElement('strong');
      row.className='metric';label.textContent=name;text.textContent=value;row.append(label,text);summary.append(row);
    }
    $('settings-lock').disabled=false;$('settings-load').textContent='Перечитать';
    $('profile-actions').disabled=!running.actionsEnabled;$('profile-save').disabled=false;
    $('profile-status').textContent='Адрес http://127.0.0.1:'+running.port+' · '+(profileExists?'Профиль уже есть. При записи потребуется подтверждение.':'Профиль ещё не создан.')+(!running.actionsEnabled?' Канал действий отключён.':'');
    $('settings-enabled').disabled=running.actionsEnabled;
    $('settings-enabled').parentElement.title=running.actionsEnabled?'Чтение требуется для канала действий.':'';
    $('settings-editor').hidden=false;$('settings-save').disabled=false;
  }
  async function load(){
    const supplied=$('admin-key').value.trim()||key;
    if(!supplied){message('Введите AdminKey из файла keys.txt.');return;}
    key=supplied;$('admin-key').value='';$('settings-save').disabled=true;
    try{
      const result=await request('GET');if(!result)return;
      if(result.status!==200)throw Error('Не удалось открыть настройки.');
      modules=result.data.modules||[];
      $('profile').hidden=!result.data.profileAvailable;profileExists=!!result.data.profileExists;
      $('profile-actions').checked=false;
      show(result.data.pending,result.data.active);
      message(result.data.restartRequired?'Настройки изменились. Для применения нужен перезапуск.':'Действующие настройки загружены.');
    }catch(e){if(e.name!=='AbortError')message(e.message);}
  }
  async function save(){
    if(!revision||!key)return;
    const port=Number($('settings-port').value);
    if(!Number.isInteger(port)||port<1024||port>65535){message('Введите номер порта от 1024 до 65535.');return;}
    const enabledInterfaces=[...$('settings-interfaces').querySelectorAll('input[data-interface]:checked')].map(e=>e.value);
    const additions=newlyAuthorized(enabledInterfaces,authorized);
    if(additions.length&&!window.confirm('Разрешить доступ к дополнительным интерфейсам на этом компьютере? Убедитесь, что у вас есть разрешение сервера.\n\n'+additions.join(', '))){
      message('Сохранение отменено.');return;
    }
    $('settings-save').disabled=true;
    try{
      const result=await request('PUT',{revision,port,cacheEnabled:$('settings-enabled').checked,
        enabledInterfaces,newlyAuthorizedInterfaces:additions});
      if(!result)return;
      if(result.status===409){show(result.data.document,active);message('Настройки изменены из другого окна. Проверьте обновлённые значения.');return;}
      if(result.status!==200){message(result.data.detail||'Проверьте значения настроек.');$('settings-save').disabled=false;return;}
      show(result.data.document,active);
      message('Сохранено. Перезапустите службу в трее и заново откройте нужные окна игры.');
    }catch(e){if(e.name!=='AbortError'){message(e.message);if(revision)$('settings-save').disabled=false;}}
  }
  $('admin-key').addEventListener('keydown',e=>{if(e.key==='Enter')load();});
  $('profile-save').addEventListener('click',exportProfile);
  $('settings-load').addEventListener('click',load);$('settings-save').addEventListener('click',save);
  $('settings-lock').addEventListener('click',lock);$('disconnect').addEventListener('click',lock);
  window.addEventListener('pagehide',lock);
  lock();
})();
