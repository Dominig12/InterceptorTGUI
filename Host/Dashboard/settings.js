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
  let key='',revision=null,active=null,controller=null,serial=0,modules=[],authorized=[];
  const message=text=>$('settings-message').textContent=text;
  function lock(){
    ++serial;controller?.abort();controller=null;key='';revision=null;active=null;modules=[];authorized=[];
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
    const s=document.settings;authorized=s.authorizedInterfaces.slice();
    $('settings-port').value=s.port;$('settings-enabled').checked=s.cacheEnabled;
    const list=$('settings-interfaces');list.replaceChildren();
    const doc=window.document;
    const runningNames=new Set(running.enabledInterfaces);
    for(const group of moduleGroups(modules,s)){
      const card=doc.createElement('section'),header=doc.createElement('div'),label=doc.createElement('label');
      const toggle=doc.createElement('input'),state=doc.createElement('span'),description=doc.createElement('p'),body=doc.createElement('div');
      card.className='module-setting';header.className='module-setting-head';label.className='check';state.className='muted';
      toggle.type='checkbox';toggle.disabled=group.names.length===0;toggle.setAttribute('aria-label','Enable '+group.id+' module');
      label.append(toggle,doc.createTextNode(group.id));header.append(label,state);
      description.className='muted';description.textContent=group.description;body.className='module-interfaces';
      const inputs=[];
      for(const name of group.names){
        const row=doc.createElement('label'),input=doc.createElement('input'),note=doc.createElement('small');
        row.className='check';input.type='checkbox';input.value=name;input.dataset.interface='true';
        input.checked=group.selected.includes(name);
        note.className='muted';note.textContent=!group.allowed.includes(name)?'New authorization required':runningNames.has(name)?'Running':'Not running';
        row.append(input,doc.createTextNode(name),note);body.append(row);
        inputs.push(input);
        input.addEventListener('change',refresh);
      }
      function refresh(){
        const count=inputs.filter(x=>x.checked).length;
        toggle.checked=inputs.length>0&&count===inputs.length;
        toggle.indeterminate=count>0&&count<inputs.length;
        state.textContent=count+' / '+inputs.length+' enabled · '+group.names.filter(n=>runningNames.has(n)).length+' running';
      }
      toggle.addEventListener('change',()=>{for(const input of inputs)input.checked=toggle.checked;refresh();});
      refresh();card.append(header,description,body);list.append(card);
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
      modules=result.data.modules||[];
      show(result.data.pending,result.data.active);
      message(result.data.restartRequired?'Saved settings differ from the running service. Restart required.':'Settings loaded. No restart pending.');
    }catch(e){if(e.name!=='AbortError')message(e.message);}
  }
  async function save(){
    if(!revision||!key)return;
    const port=Number($('settings-port').value);
    if(!Number.isInteger(port)||port<1024||port>65535){message('Port must be between 1024 and 65535.');return;}
    const enabledInterfaces=[...$('settings-interfaces').querySelectorAll('input[data-interface]:checked')].map(e=>e.value);
    const additions=newlyAuthorized(enabledInterfaces,authorized);
    if(additions.length&&!window.confirm('Authorize the following additional interfaces on this local installation? Only enable capture where permitted by the server/operator.\n\n'+additions.join(', '))){
      message('Save cancelled. No settings changed.');return;
    }
    $('settings-save').disabled=true;
    try{
      const result=await request('PUT',{revision,port,cacheEnabled:$('settings-enabled').checked,
        enabledInterfaces,newlyAuthorizedInterfaces:additions});
      if(!result)return;
      if(result.status===409){show(result.data.document,active);message('Settings changed elsewhere. Review the current values before saving again.');return;}
      if(result.status!==200){message(result.data.detail||'Invalid settings.');$('settings-save').disabled=false;return;}
      show(result.data.document,active);
      message('Configuration saved. Use Restart service in the tray to apply changes, then reopen affected game windows.');
    }catch(e){if(e.name!=='AbortError'){message(e.message);if(revision)$('settings-save').disabled=false;}}
  }
  $('settings-load').addEventListener('click',load);$('settings-save').addEventListener('click',save);
  $('settings-lock').addEventListener('click',lock);$('disconnect').addEventListener('click',lock);
  window.addEventListener('pagehide',lock);
  lock();
})();
