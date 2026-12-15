(function(){
  'use strict';
  const $=id=>document.getElementById(id);
  const descriptions={
    GpsTrackerUltimateV1:'GPS tracking, maps and telescience',
    ArcadeScienceBM:'Arcade interfaces and local simulator',
    AutoChemMaster:'Chemistry catalog and planner · preview channel'
  };
  let key='',busy=false,generation=0,rows=[];
  const selected=new Set();
  const message=s=>$('services-message').textContent=s;
  function lock(){
    generation++;key='';rows=[];selected.clear();busy=false;
    $('services-key').value='';$('services-editor').hidden=true;$('services-list').replaceChildren();
    message('Enter the admin key. Windows managed installations only.');
  }
  async function request(path='',method='GET'){
    const response=await fetch('/api/v1/admin/services'+path,{method,headers:{Authorization:'Bearer '+key},cache:'no-store',credentials:'omit'});
    if(response.status===401||response.status===403){lock();throw Error('Admin access denied.');}
    if(response.status===404){lock();throw Error('Service management requires Windows managed mode.');}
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
      const title=document.createElement('h3');title.textContent=s.id;
      const state=document.createElement('span');state.className='pill';state.textContent=s.state==='notInstalled'?'Not installed':s.state==='running'?'Running':'Stopped';
      header.append(title,state);
      const desc=document.createElement('p');desc.className='muted';desc.textContent=descriptions[s.id]||'';
      const ver=document.createElement('p');ver.textContent='Installed: '+(s.installedVersion||'—')+' · Latest checked: '+(s.availableVersion||'—')+(s.actionAccess?' · Action access':'');
      const controls=document.createElement('div');controls.className='toolbar';
      controls.append(button('Check',()=>operate(s,'check'),false));
      controls.append(button(s.installedVersion?'Update':'Install',()=>operate(s,'install'),s.state==='running'));
      if(s.state==='running'){
        controls.append(button('Stop',()=>operate(s,'stop'),false));
        if(s.webUrl){const a=document.createElement('a');a.textContent='Open UI';a.href='http://127.0.0.1:5092/';a.target='_blank';a.rel='noopener noreferrer';controls.append(a);}
      }else if(s.installedVersion){
        const label=document.createElement('label');label.className='check';const check=document.createElement('input');
        check.type='checkbox';check.checked=selected.has(s.id);check.disabled=busy;
        check.addEventListener('change',()=>{if(check.checked)selected.add(s.id);else selected.delete(s.id);});
        label.append(check,document.createTextNode('Allow action access'));controls.append(label,button('Start',()=>operate(s,'start'),false));
      }
      card.append(header,desc,ver,controls);list.append(card);
    }
    $('services-editor').hidden=false;
  }
  async function reload(silent=false){
    if(!key||busy)return;
    const my=generation;busy=true;
    try{const data=await request();if(my!==generation)return;rows=data;if(!silent)message('Services loaded.');}
    catch(e){if(my===generation)message(e.message);}
    finally{if(my===generation){busy=false;if(key)render();}}
  }
  async function operate(s,op){
    if(!key||busy)return;
    const actions=op==='start'&&selected.has(s.id);
    if(op==='install'&&!confirm('Download and install the verified release of '+s.id+' from GitHub?'))return;
    if(actions&&!confirm('Allow this application to use the host action key? Only enable this for interfaces explicitly authorized by the server operator.'))return;
    if(op==='stop'&&!confirm('Stop '+s.id+'? Active work may be interrupted.'))return;
    const my=generation;busy=true;render();message(op+' · '+s.id+'…');
    try{
      const data=await request('/'+encodeURIComponent(s.id)+'/'+op+'?actions='+actions,'POST');
      if(my!==generation)return;
      rows=rows.map(x=>x.id===data.id?data:x);selected.delete(s.id);message(op+' complete · '+s.id);
    }catch(e){if(my===generation)message(e.message);}
    finally{if(my===generation){busy=false;if(key)render();}}
  }
  async function all(op){
    if(!key||busy)return;
    if(op==='install'&&!confirm('Install or update all stopped tools from the fixed GitHub release repositories? Running applications are skipped.'))return;
    const my=generation;busy=true;render();let failed=[];
    try{
      for(const s of rows.slice()){
        if(my!==generation)return;
        if(op==='install'&&s.state==='running')continue;
        message(op+' · '+s.id+'…');
        try{const data=await request('/'+encodeURIComponent(s.id)+'/'+op,'POST');if(my!==generation)return;rows=rows.map(x=>x.id===data.id?data:x);render();}
        catch(e){failed.push(s.id+': '+e.message);}
      }
      if(my===generation)message(failed.length?failed.join(' · '):'Completed. Running applications were not updated.');
    }finally{if(my===generation){busy=false;if(key)render();}}
  }
  $('services-load').addEventListener('click',()=>{const supplied=$('services-key').value.trim();if(supplied){key=supplied;$('services-key').value='';generation++;busy=false;}if(key)reload();else message('Admin key required.');});
  $('services-lock').addEventListener('click',lock);$('disconnect').addEventListener('click',lock);
  $('services-check-all').addEventListener('click',()=>all('check'));$('services-update-all').addEventListener('click',()=>all('install'));
  window.addEventListener('pagehide',lock);
  setInterval(()=>{if(key&&!busy&&!$('services').hidden)reload(true);},5000);
  lock();
})();