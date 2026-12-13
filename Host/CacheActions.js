(function createActionChannel(settings,stream,current) {
  'use strict';
  if (typeof document === 'undefined') return;
  var polling=false;
  var own=function(o,k){return Object.prototype.hasOwnProperty.call(o,k);};
  function visible(el) {
    return !!el && el.isConnected !== false && el.getClientRects().length > 0 &&
      window.getComputedStyle(el).visibility === 'visible' &&
      window.getComputedStyle(el).display !== 'none';
  }
  function ready() {
    var c=current();
    if(!c||document.visibilityState==='hidden'||(['Gps','Telesci','ProblemComputer','ArcadeTetris','NtosTetris'].indexOf(c.name)<0))return null;
    // The observer runs before the app reducer. Confirm the currently rendered backend
    // is interactive too; a pending/suspended/new window must never receive the old action.
    try{
      var store=window.__store__,backend=store&&store.getState().backend;
      var config=backend&&backend.config;
      if(!config||backend.suspended||backend.suspending||config.status!==2||
          config.interface!==c.name||!config.window||config.window.key!==c.key)return null;
    }catch(_){return null;}
    return c;
  }
  function matches(command,context) {
    var c=ready();
    return c && c.epoch===context.epoch && c.sequence===context.sequence &&
      c.name===context.name && c.key===context.key &&
      command.sequence===context.sequence && command.interfaceName===context.name &&
      command.windowKey===context.key && Date.parse(command.expiresAt)>Date.now();
  }
  function post(path,body) {
    var controller=typeof AbortController==='function'?new AbortController():null;
    var timeout=controller?setTimeout(function(){controller.abort();},5000):null;
    var options={method:'POST',headers:{'Content-Type':'application/json','Authorization':'Bearer '+settings.key},
      body:JSON.stringify(body),credentials:'omit',cache:'no-store',redirect:'error'};
    if(controller) options.signal=controller.signal;
    return fetch(settings.endpoint+'/actions/'+path,options).then(function(response){
      if(timeout) clearTimeout(timeout);return response;
    },function(error){if(timeout) clearTimeout(timeout);throw error;});
  }
  function section(title) {
    var list=Array.prototype.filter.call(document.querySelectorAll('.Section__titleText'),function(el){
      return visible(el)&&el.textContent.trim()===title;
    });
    return list.length===1?list[0].closest('.Section'):null;
  }
  function button(container,label,icon) {
    if(!container)return null;
    var list=Array.prototype.filter.call(container.querySelectorAll('[role="button"]'),function(el){
      return visible(el)&&el.getAttribute('aria-disabled')!=='true'&&
        !el.classList.contains('Button--disabled')&&(label===null||el.textContent.trim()===label)&&
        (!icon||el.querySelector('.fa-'+icon));
    });
    return list.length===1?list[0]:null;
  }
  function flag(v){return v===true||v===1;}
  function empty(p){return p&&typeof p==='object'&&!Array.isArray(p)&&Object.keys(p).length===0;}
  function integer(p,name,min,max){
    if(!p||typeof p!=='object'||Array.isArray(p)||Object.keys(p).length!==1||!own(p,name))return null;
    var n=p[name];return typeof n==='number'&&isFinite(n)&&Math.floor(n)===n&&n>=min&&n<=max?n:null;
  }
  // Enter a value through the normal visible slider editor, not private React callbacks or raw topics.
  function edit(title,n,command,context){
    var container=section(title);
    if(!container)return Promise.resolve('rejected');
    var sliders=Array.prototype.filter.call(container.querySelectorAll('.Slider'),visible);
    if(sliders.length!==1||(document.activeElement&&/^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement.tagName)))
      return Promise.resolve('rejected');
    var slider=sliders[0],input=slider.querySelector('input.NumberInput__input');
    if(!input||visible(input))return Promise.resolve('rejected');
    var rect=slider.getBoundingClientRect();
    var event={bubbles:true,cancelable:true,button:0,clientX:rect.left+2,clientY:rect.top+2,screenX:0,screenY:0};
    slider.dispatchEvent(new MouseEvent('mousedown',event));
    document.dispatchEvent(new MouseEvent('mouseup',event));
    return new Promise(function(resolve){
      setTimeout(function(){
        try{
          if(!matches(command,context)||!visible(input)||document.activeElement!==input){
            if(visible(input))input.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true}));
            resolve('rejected');return;
          }
          input.value=String(n);
          input.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true,cancelable:true}));
          resolve('dispatched');
        }catch(_){resolve('unknown');}
      },80);
    });
  }
  function execute(command,context){
    if(!matches(command,context))return Promise.resolve('rejected');
    var data=context.data,params=command.parameters,action=command.action,el=null;
    if(context.name==='Gps'){
      var icons={power:'power-off',updating:flag(data.updating)?'unlock':'lock',globalmode:'sync'};
      if(!empty(params)||!own(icons,action))return Promise.resolve('rejected');
      el=button(section('Control'),null,icons[action]);
    }else if(context.name==='ProblemComputer'){
      if(!empty(params))return Promise.resolve('rejected');
      var label=action==='back_to_menu'?(data.screen==='game'?'Назад в меню':data.screen==='result'?'В меню':null):
        action==='play_again'&&data.screen==='result'?'Играть ещё':null;
      if(!label)return Promise.resolve('rejected');
      el=button(document,label,null);
    }else if(context.name==='ArcadeTetris'||context.name==='NtosTetris'){
      if(!empty(params))return Promise.resolve('rejected');
      var controls=section('Управление');
      if(action==='start')el=button(controls,'Старт',null)||button(controls,'Новая игра',null);
      else if(action==='pause')el=button(controls,'Пауза',null)||button(controls,'Продолжить',null);
      else return Promise.resolve('rejected');
    }else{
      if(!flag(data.telepad))return Promise.resolve('rejected');
      var sliders={setRotation:['Set Bearing',-900,900],setAngle:['Set Elevation',1,90],setSector:['Set Sector',5,15]};
      if(own(sliders,action)){
        var spec=sliders[action],n=integer(params,'ref',spec[1],spec[2]);
        return n===null?Promise.resolve('rejected'):edit(spec[0],n,command,context);
      }
      if(action==='set_power'){
        var power=integer(params,'power',5,100);
        if(power===null||!Array.isArray(data.power_possible)||!data.power_possible.some(function(p){
          return Array.isArray(p)&&p[0]===power&&(p[1]===1||p[1]===2);
        }))return Promise.resolve('rejected');
        el=button(section('Set Power'),String(power),null);
      }else{
        var labels={send:'Send',receive:'Receive',recalibrate:'Recalibrate Crystals',eject:'Eject Crystals',eject_gps:'Eject GPS'};
        if(!empty(params)||!own(labels,action))return Promise.resolve('rejected');
        if(action==='eject'&&!(data.crystals>0)||action==='eject_gps'&&!flag(data.inserted_gps))
          return Promise.resolve('rejected');
        el=button(section('Extra Functions'),labels[action],null);
      }
    }
    if(!el||!matches(command,context))return Promise.resolve('rejected');
    try{el.click();return Promise.resolve('dispatched');}catch(_){return Promise.resolve('unknown');}
  }
  setInterval(function(){
    var context=ready();
    if(polling||!context)return;
    polling=true;
    post('poll',{sessionId:settings.session,streamId:stream,sequence:context.sequence,
      interfaceName:context.name,windowKey:context.key}).then(function(response){
      if(response.status===204||!response.ok)return null;
      return response.json();
    }).then(function(command){
      if(!command||typeof command.id!=='string')return;
      return Promise.resolve().then(function(){return execute(command,context);})
        .catch(function(){return 'unknown';}).then(function(state){
          return post('report',{sessionId:settings.session,streamId:stream,id:command.id,state:state});
        });
    }).catch(function(){ /* Never retry a game action after an ambiguous response. */ })
      .then(function(){polling=false;});
  },1000);
})
