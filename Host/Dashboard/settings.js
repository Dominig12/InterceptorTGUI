(function(){
  'use strict';
  const $=id=>document.getElementById(id);
  let key='',revision=null,active=null,controller=null,serial=0;
  const message=text=>$('settings-message').textContent=text;
  function lock(){
    ++serial;controller?.abort();controller=null;key='';revision=null;active=null;
    $('admin-key').value='';$('settings-editor').hidden=true;$('settings-interfaces').replaceChildren();
    $('settings-active').textContent='';$('settings-save').disabled=true;
    message('Enter the admin key to load local configuration.');
  }
  async function request(method,body){
    const my=++serial;controller?.abort();controller=new AbortController();
    const response=await fetch('/api/v1/admin/settings',{method,headers:{
      Authorization:'Bearer '+key,...(body?{'Content-Type':'application/json'}:{})},
      body:body?JSON.stringify(body):undefined,signal:controller.signal,cache:'no-store',credentials:'omit'});
    if(my!==serial)return null;
    if(response.status===401||response.status===403){lock();throw Error('Admin access denied.');}
    if(response.status===404){lock();throw Error('Managed settings are not enabled. Use the Windows setup launcher.');}
    const data=await response.json();
    if(my!==serial)return null;
    if(!response.ok&&response.status!==409&&response.status!==400)throw Error('HTTP '+response.status);
    return {status:response.status,data};
  }
  function show(document, running){
    revision=document.revision;active=running;
    const s=document.settings;
    $('settings-port').value=s.port;$('settings-enabled').checked=s.cacheEnabled;
    const list=$('settings-interfaces');list.replaceChildren();
    for(const name of s.authorizedInterfaces){
      const label=window.document.createElement('label'),input=window.document.createElement('input');
      label.className='check';input.type='checkbox';input.value=name;input.checked=s.enabledInterfaces.includes(name);
      label.append(input,window.document.createTextNode(name));list.append(label);
    }
    $('settings-active').textContent=JSON.stringify(running,null,2);
    $('settings-editor').hidden=false;$('settings-save').disabled=false;
  }
  async function load(){
    const supplied=$('admin-key').value.trim()||key;
    if(!supplied){message('Admin key required.');return;}
    key=supplied;$('admin-key').value='';$('settings-save').disabled=true;
    try{
      const result=await request('GET');if(!result)return;
      if(result.status!==200)throw Error('Unable to load settings.');
      show(result.data.pending,result.data.active);
      message(result.data.restartRequired?'Saved settings differ from the running service. Restart required.':'Settings loaded. No restart pending.');
    }catch(e){if(e.name!=='AbortError')message(e.message);}
  }
  async function save(){
    if(!revision||!key)return;
    const port=Number($('settings-port').value);
    if(!Number.isInteger(port)||port<1024||port>65535){message('Port must be between 1024 and 65535.');return;}
    $('settings-save').disabled=true;
    try{
      const result=await request('PUT',{revision,port,cacheEnabled:$('settings-enabled').checked,
        enabledInterfaces:[...$('settings-interfaces').querySelectorAll('input:checked')].map(e=>e.value)});
      if(!result)return;
      if(result.status===409){show(result.data.document,active);message('Settings changed elsewhere. Review the current values before saving again.');return;}
      if(result.status!==200){message(result.data.detail||'Invalid settings.');$('settings-save').disabled=false;return;}
      show(result.data.document,active);
      message('Configuration saved. Restart the service manually to apply changes.');
    }catch(e){if(e.name!=='AbortError'){message(e.message);if(revision)$('settings-save').disabled=false;}}
  }
  $('settings-load').addEventListener('click',load);$('settings-save').addEventListener('click',save);
  $('settings-lock').addEventListener('click',lock);$('disconnect').addEventListener('click',lock);
  window.addEventListener('pagehide',lock);
  lock();
})();
