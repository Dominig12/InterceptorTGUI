(function createActionChannel(settings,stream,current) {
  'use strict';
  if (typeof document === 'undefined') return;
  var polling=false,lastPoll=0,rejectionDetail=null;
  var own=function(o,k){return Object.prototype.hasOwnProperty.call(o,k);};
  function visible(el) {
    return !!el && el.isConnected !== false && el.getClientRects().length > 0 &&
      window.getComputedStyle(el).visibility === 'visible' &&
      window.getComputedStyle(el).display !== 'none';
  }
  function ready(allowPending) {
    var c=current(allowPending===true);
    if(!c||document.visibilityState==='hidden'||(['Gps','Telesci','ProblemComputer','ArcadeTetris','NtosTetris','ChemDispenser'].indexOf(c.name)<0))return null;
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
    // A guarded placement carries the actual fixed board and active cells. Capture revisions
    // may advance while its HTTP poll is in flight; other actions keep exact sequence matching.
    var guarded=command.action==='move_sequence'&&(context.name==='ArcadeTetris'||context.name==='NtosTetris');
    var c=ready(guarded);
    return c && c.epoch===context.epoch && (guarded||c.sequence===context.sequence) &&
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
  function button(container,label,icon,equivalent) {
    if(!container)return null;
    var list=Array.prototype.filter.call(container.querySelectorAll('[role="button"]'),function(el){
      return visible(el)&&el.getAttribute('aria-disabled')!=='true'&&
        !el.classList.contains('Button--disabled')&&(label===null||el.textContent.trim()===label)&&
        (!icon||el.querySelector('.fa-'+icon));
    });
    return list.length===1||equivalent===true&&list.length>0?list[0]:null;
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
  // A bounded sequence of ordinary keyboard events, guarded against stale visible state.
  // Never changes the game engine or invokes a score/result action.
  function readBoard(){
    var canvases=document.querySelectorAll('.ArcadeTetris__canvas');
    if(canvases.length!==1||!visible(canvases[0]))return null;
    var c=canvases[0],cell=c.width/10;
    if((cell!==20&&cell!==22)||c.height!==20*cell)return null;
    var palette={'0,240,240':'I','240,240,0':'O','160,0,240':'T','0,240,0':'S','240,0,0':'Z','0,0,240':'J','240,160,0':'L'};
    var pixels=c.getContext('2d').getImageData(0,0,c.width,c.height).data,result='';
    for(var r=0;r<20;r++)for(var col=0;col<10;col++){
      var i=4*((r*cell+Math.floor(cell/2))*c.width+col*cell+Math.floor(cell/2));
      result+=palette[pixels[i]+','+pixels[i+1]+','+pixels[i+2]]||'.';
    }
    return result;
  }
  function sameCells(a,b){return a.slice().sort(function(x,y){return x-y;}).join(',')===b.slice().sort(function(x,y){return x-y;}).join(',');}
  function coordinates(a){return a.map(function(i){return [Math.floor(i/10),i%10];});}
  function indexes(a){return a.map(function(c){return c[0]*10+c[1];});}
  function shifted(a,dr,dc){return a.map(function(c){return [c[0]+dr,c[1]+dc];});}
  function fits(a,fixed){return a.length===4&&indexes(a).filter(function(x,i,all){return all.indexOf(x)===i;}).length===4&&a.every(function(c){return c[0]>=0&&c[0]<20&&c[1]>=0&&c[1]<10&&fixed[c[0]*10+c[1]]==='.';});}
  function activeCells(fixed,kind){
    var actual=readBoard(),a=[];
    if(!actual)return null;
    for(var i=0;i<200;i++){
      if(fixed[i]!=='.'){if(actual[i]!==fixed[i])return null;}
      else if(actual[i]!=='.'){if(actual[i]!==kind)return null;a.push(i);}
    }
    return a.length===4?a:null;
  }
  function simulate(a,key,fixed){
    if(key==='L'||key==='R'){
      var moved=shifted(a,0,key==='L'?-1:1);
      return fits(moved,fixed)?moved:null;
    }
    if(key==='U'){
      var r=0,c=0;
      a.forEach(function(x){r+=x[0]/4;c+=x[1]/4;});
      var rotated=a.map(function(x){return [Math.round(r+x[1]-c),Math.round(c-x[0]+r)];});
      var kicks=[0,-1,1,-2,2];
      for(var i=0;i<kicks.length;i++){var kicked=shifted(rotated,0,kicks[i]);if(fits(kicked,fixed))return kicked;}
      return null;
    }
    if(key==='D'){
      while(fits(shifted(a,1,0),fixed))a=shifted(a,1,0);
      return a;
    }
    return null;
  }
  function visibleTetrisCounters(){
    var result=Object.create(null),nodes=document.querySelectorAll('.ArcadeTetris__stat');
    Array.prototype.forEach.call(nodes,function(el){
      if(!visible(el)||el.children.length<2)return;
      var label=el.children[0].textContent.trim(),raw=el.children[1].textContent.trim();
      if(/^\d{1,10}$/.test(raw))result[label]=Number(raw);
    });
    return {score:result['Счёт'],lines:result['Линии']};
  }
  function tetrisSequence(command,context){
    var p=command.parameters;
    function validCells(a){return Array.isArray(a)&&a.length===4&&a.every(function(n,i){return Number.isInteger(n)&&n>=0&&n<200&&a.indexOf(n)===i;});}
    // Unlike fields(), this payload has two arrays. Validate its exact shape, then each type.
    if(!p||typeof p!=='object'||Array.isArray(p)||Object.keys(p).length!==5||
       !['fixed','active','kind','keys','landing'].every(function(n){return own(p,n);})||
       typeof p.fixed!=='string'||!/^([.IOTSZJL]){200}$/.test(p.fixed)||
       typeof p.kind!=='string'||!(/^[IOTSZJL]$/).test(p.kind)||typeof p.keys!=='string'||!(/^[LRU]{0,23}D$/).test(p.keys)||
       !validCells(p.active)||!validCells(p.landing)||!matches(command,context)||editing()||
       !context.data.display||context.data.display.paused!==false||context.data.display.gameOver!==false||
       !button(section('Управление'),'Пауза',null))return Promise.resolve('rejected');
    // Do not accept a later piece even if its color/coordinates happen to match.
    var counters=visibleTetrisCounters();
    if(!context.tetrisCounters||counters.score!==context.tetrisCounters.score||
       counters.lines!==context.tetrisCounters.lines||
       !Number.isInteger(counters.score)||!Number.isInteger(counters.lines))
      return Promise.resolve('rejected');
    var actual=activeCells(p.fixed,p.kind);
    if(!actual)return Promise.resolve('rejected');
    var a=coordinates(actual),expected=coordinates(p.active);
    var dr=Math.min.apply(null,a.map(function(x){return x[0];}))-Math.min.apply(null,expected.map(function(x){return x[0];}));
    if(dr<0||!sameCells(actual,indexes(shifted(expected,dr,0))))return Promise.resolve('rejected');
    var positions=[],pos=a;
    for(var i=0;i<p.keys.length;i++){
      pos=simulate(pos,p.keys[i],p.fixed);
      if(!pos)return Promise.resolve('rejected');
      positions.push(indexes(pos));
    }
    if(!sameCells(positions[positions.length-1],p.landing))return Promise.resolve('rejected');
    var keys={L:['ArrowLeft',37],R:['ArrowRight',39],U:['ArrowUp',38],D:[' ',32]};
    var sent=0;
    for(var j=0;j<p.keys.length;j++){
      if(!matches(command,context))return Promise.resolve(sent?'unknown':'rejected');
      var observed=activeCells(p.fixed,p.kind);
      if(!observed||!sameCells(observed,j===0?actual:positions[j-1]))return Promise.resolve(sent?'unknown':'rejected');
      var k=keys[p.keys[j]],event=new KeyboardEvent('keydown',{key:k[0],keyCode:k[1],which:k[1],bubbles:true,cancelable:true});
      if(context.name==='NtosTetris'&&event.keyCode!==k[1]){
        try{Object.defineProperty(event,'keyCode',{get:(function(value){return function(){return value;};})(k[1])});}catch(_){return Promise.resolve(sent?'unknown':'rejected');}
        if(event.keyCode!==k[1])return Promise.resolve(sent?'unknown':'rejected');
      }
      document.dispatchEvent(event);sent++;
    }
    return Promise.resolve('dispatched');
  }
  function execute(command,context){
    if(!matches(command,context)){rejectionDetail='capture_changed';return Promise.resolve('rejected');}
    var data=context.data,params=command.parameters,action=command.action,el=null;
    if(context.name==='Gps'){
      var icons={power:'power-off',updating:flag(data.updating)?'unlock':'lock',globalmode:'sync'};
      if(!empty(params)||!own(icons,action))return Promise.resolve('rejected');
      el=button(section('Control'),null,icons[action]);
    }else if(context.name==='ChemDispenser'){
      if(!flag(data.isBeakerLoaded)||data.recordingRecipe!=null&&data.recordingRecipe!==false&&data.recordingRecipe!==0||editing())return Promise.resolve('rejected');
      if(action==='amount'){
        var target=integer(params,'target',1,1000);
        if(target===null)return Promise.resolve('rejected');
        var doseSections=Array.prototype.filter.call(document.querySelectorAll('.Section__titleText'),function(n){
          return visible(n)&&n.textContent.trim().indexOf('Доза:')===0;
        });
        if(doseSections.length!==1)return Promise.resolve('rejected');
        el=button(doseSections[0].closest('.Section'),'+'+target,null);
      }else if(action==='dispense'){
        if(!fields(params,['reagent'])||!Array.isArray(data.chemicals))return Promise.resolve('rejected');
        var chem=data.chemicals.filter(function(c){return c.id===params.reagent;});
        if(chem.length!==1||typeof chem[0].title!=='string')return Promise.resolve('rejected');
        // Categories, favourites and recent entries render equivalent buttons.
        // Accept duplicates only for a unique reagent title in the backend.
        if(data.chemicals.filter(function(c){return c.title===chem[0].title;}).length!==1)return Promise.resolve('rejected');
        // Never confuse a recipe-card button with a chemical button. The
        // selected TGUI tab is explicitly identified by its published class.
        var tabs=Array.prototype.filter.call(document.querySelectorAll('.Tabs__Tab.Tab--selected'),function(tab){
          return visible(tab)&&/^Реагенты\s*\(\d+\)$/.test(tab.textContent.trim());
        });
        if(tabs.length!==1){rejectionDetail='control_unavailable';return Promise.resolve('rejected');}
        el=button(document,chem[0].title,null,true);
      }else if(action==='store'||action==='unstore'){
        if(!fields(params,['id']))return Promise.resolve('rejected');
        var contents=action==='store'?data.beakerContents:data.storedContents;
        if(!Array.isArray(contents))return Promise.resolve('rejected');
        var item=contents.filter(function(c){return c.id===params.id;});
        if(item.length!==1||typeof item[0].name!=='string')return Promise.resolve('rejected');
        var panel=section(action==='store'?'Ёмкость':'Хранилище');
        if(!panel)return Promise.resolve('rejected');
        var rows=Array.prototype.filter.call(panel.querySelectorAll('tr,.Table__row'),function(row){
          return visible(row)&&Array.prototype.some.call(row.querySelectorAll('td,.Table__cell'),function(cell){
            var t=cell.textContent.trim();return t.indexOf('u '+item[0].name) >= 0 &&
              (t.slice(t.indexOf('u '+item[0].name)+2+item[0].name.length).trim()===''||
               t.slice(t.indexOf('u '+item[0].name)+2+item[0].name.length).trim().indexOf('(')===0);
          });
        });
        if(rows.length!==1)return Promise.resolve('rejected');
        el=button(rows[0],null,action==='store'?'upload':'download');
      }else return Promise.resolve('rejected');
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
      if(action==='move_sequence')return tetrisSequence(command,context);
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
    if(!el){rejectionDetail='control_unavailable';return Promise.resolve('rejected');}
    if(!matches(command,context)){rejectionDetail='capture_changed';return Promise.resolve('rejected');}
    try{el.click();return Promise.resolve('dispatched');}catch(_){return Promise.resolve('unknown');}
  }
  setInterval(function(){
    var context=ready();
    if(polling||!context)return;
    if(context.name==='ArcadeTetris'||context.name==='NtosTetris'){
      var display=context.data.display;
      context=Object.assign({},context,{tetrisCounters:display?{score:display.score,lines:display.lines}:null});
    }
    var interval=(context.name==='ArcadeTetris'||context.name==='NtosTetris')?50:(context.name==='ProblemComputer'||context.name==='ChemDispenser')?100:1000;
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
      rejectionDetail=null;
      return Promise.resolve().then(function(){return execute(command,context);})
        .catch(function(){return 'unknown';}).then(function(state){
          return post('report',{sessionId:settings.session,streamId:stream,id:command.id,state:state,detail:state==='rejected'?(rejectionDetail||'local_validation'):null});
        });
    }).catch(function(){ /* Never retry a game action after an ambiguous response. */ })
      .then(function(){polling=false;});
  },50);
})
