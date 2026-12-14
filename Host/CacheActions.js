(function createActionChannel(settings,stream,current) {
  'use strict';
  if (typeof document === 'undefined') return;
  var polling=false,lastPoll=0;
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
  function fields(p,names){
    return p&&typeof p==='object'&&!Array.isArray(p)&&Object.keys(p).length===names.length&&
      names.every(function(n){return own(p,n)&&typeof p[n]==='string';});
  }
  function editing(){return document.activeElement&&/^(INPUT|TEXTAREA|SELECT)$/.test(document.activeElement.tagName);}
  function chooseProblem(command,context){
    var p=command.parameters, icons={math:'calculator',wires:'plug',signal:'wave-square'},
      labels={Easy:'Лёгкая',Medium:'Средняя',Hard:'Сложная'};
    if(context.data.screen!=='menu'||!fields(p,['game','difficulty'])||!own(icons,p.game)||!own(labels,p.difficulty))
      return Promise.resolve('rejected');
    var game=button(section('Выберите мини-игру'),null,icons[p.game]);
    if(!game)return Promise.resolve('rejected');
    game.click();
    return new Promise(function(resolve){
      setTimeout(function(){
        try{
          if(!matches(command,context)){resolve('rejected');return;}
          var difficulty=button(section('Выберите сложность'),labels[p.difficulty],null);
          if(!difficulty){resolve('rejected');return;}
          difficulty.click();resolve('dispatched');
        }catch(_){resolve('unknown');}
      },80);
    });
  }
  function answerProblem(command,context){
    var p=command.parameters, game=context.data.currentGame;
    if(context.data.screen!=='game'||(game!=='math'&&game!=='signal')||
       !fields(p,['answer'])||p.answer.length>32||! /^-?\d+(?:\.\d+)?$/.test(p.answer)||editing())
      return Promise.resolve('rejected');
    var parent=section(game==='math'?'Математическая задача':'Дешифровка сигнала');
    if(!parent)return Promise.resolve('rejected');
    var inputs=Array.prototype.filter.call(parent.querySelectorAll('input.Input__input'),visible);
    if(inputs.length!==1||inputs[0].disabled||inputs[0].readOnly||inputs[0].value)return Promise.resolve('rejected');
    var input=inputs[0];
    input.focus();input.value=p.answer;
    // The real Input commits on blur; wait for its onChange/render before clicking Answer.
    input.dispatchEvent(new Event('input',{bubbles:true}));
    input.blur();
    return new Promise(function(resolve){
      setTimeout(function(){
        try{
          if(!matches(command,context)||!visible(input)||input.value!==p.answer){resolve('rejected');return;}
          var submit=button(parent,'Ответить',null);
          if(!submit){resolve('rejected');return;}
          submit.click();resolve('dispatched');
        }catch(_){resolve('unknown');}
      },80);
    });
  }
  function wireNode(p,context){
    var colors={red:'231,76,60',blue:'52,152,219',green:'46,204,113',yellow:'241,196,15',purple:'155,89,182',orange:'230,126,34',cyan:'26,188,156'};
    if(!fields(p,['side','color'])||!own(colors,p.color)||(p.side!=='left'&&p.side!=='right'))return null;
    var pairs=context.data.gameData&&context.data.gameData.pairs;
    if(!Array.isArray(pairs)||pairs.filter(function(x){return x&&x.color===p.color;}).length!==1)return null;
    var parent=section('Соедините провода');
    if(!parent)return null;
    var nodes=Array.prototype.filter.call(parent.querySelectorAll('[style]'),function(el){
      if(!visible(el)||!el.style||el.style.width!=='110px'||el.style.height!=='40px')return false;
      var left=el.style.borderTopLeftRadius==='6px'&&el.style.borderTopRightRadius==='0px';
      var right=el.style.borderTopRightRadius==='6px'&&el.style.borderTopLeftRadius==='0px';
      if(p.side==='left'?!left:!right)return false;
      if(el.querySelector('.fa-check'))return false;
      return Array.prototype.some.call(el.querySelectorAll('[style]'),function(child){
        return visible(child)&&child.style.width==='14px'&&child.style.height==='14px'&&
          window.getComputedStyle(child).backgroundColor.replace(/\s/g,'')==='rgb('+colors[p.color]+')';
      });
    });
    return nodes.length===1?nodes[0]:null;
  }
  function tetrisKey(command,context){
    var keys={left:['ArrowLeft',37],right:['ArrowRight',39],down:['ArrowDown',40],rotate:['ArrowUp',38],drop:[' ',32]};
    var p=command.parameters;
    if(!fields(p,['key'])||!own(keys,p.key)||editing()||
       !context.data.display||context.data.display.paused!==false||context.data.display.gameOver!==false||
       !button(section('Управление'),'Пауза',null))return Promise.resolve('rejected');
    var k=keys[p.key],event=new KeyboardEvent('keydown',{key:k[0],keyCode:k[1],which:k[1],bubbles:true,cancelable:true});
    // NtosTetris uses legacy keyCode; do not send if the engine cannot represent it.
    if(context.name==='NtosTetris'&&event.keyCode!==k[1]){
      try{Object.defineProperty(event,'keyCode',{get:function(){return k[1];}});}catch(_){return Promise.resolve('rejected');}
      if(event.keyCode!==k[1])return Promise.resolve('rejected');
    }
    if(!matches(command,context))return Promise.resolve('rejected');
    document.dispatchEvent(event);return Promise.resolve('dispatched');
  }
  function execute(command,context){
    if(!matches(command,context))return Promise.resolve('rejected');
    var data=context.data,params=command.parameters,action=command.action,el=null;
    if(context.name==='Gps'){
      var icons={power:'power-off',updating:flag(data.updating)?'unlock':'lock',globalmode:'sync'};
      if(!empty(params)||!own(icons,action))return Promise.resolve('rejected');
      el=button(section('Control'),null,icons[action]);
    }else if(context.name==='ProblemComputer'){
      if(action==='select_game')return chooseProblem(command,context);
      if(action==='submit_answer')return answerProblem(command,context);
      if(action==='click_wire'){
        if(data.screen!=='game'||data.currentGame!=='wires')return Promise.resolve('rejected');
        el=wireNode(params,context);
        if(!el||!matches(command,context))return Promise.resolve('rejected');
        el.click();return Promise.resolve('dispatched');
      }
      if(!empty(params))return Promise.resolve('rejected');
      if(action==='submit_connections'||action==='reset_connections'){
        if(data.screen!=='game'||data.currentGame!=='wires')return Promise.resolve('rejected');
        el=button(section('Соедините провода'),action==='submit_connections'?'Подтвердить':'Сброс',null);
        if(!el||!matches(command,context))return Promise.resolve('rejected');
        el.click();return Promise.resolve('dispatched');
      }
      var label=action==='back_to_menu'?(data.screen==='game'?'Назад в меню':data.screen==='result'?'В меню':null):
        action==='play_again'&&data.screen==='result'?'Играть ещё':null;
      if(!label)return Promise.resolve('rejected');
      el=button(document,label,null);
    }else if(context.name==='ArcadeTetris'||context.name==='NtosTetris'){
      if(action==='move')return tetrisKey(command,context);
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
    var interval=(context.name==='ArcadeTetris'||context.name==='NtosTetris')?100:1000;
    var now=Date.now();
    if(now-lastPoll<interval)return;
    lastPoll=now;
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
  },100);
})
