(function (settings) {
  'use strict';
  if (typeof window.__interceptorTguiObserve === 'function') return;
  if (!settings || typeof fetch !== 'function') return;
  var stream = 'window-' + Date.now().toString(36) + '-' +
    Math.random().toString(36).slice(2) + '-' + Math.random().toString(36).slice(2);
  var seq = 0, epoch = 0, sentEpoch = -1;
  var cfg = null, data = Object.create(null), active = false;
  var pending = null, inFlight = null, retryTimer = null, delay = 250, disabled = false;
  var excluded = /^(client|ckey|address|computer_id|computerid|ip|ipaddress|token|access_token|refresh_token|authorization|password|secret|api_key|apikey|cookie|session_token|viewer|__proto__|constructor|prototype)$/i;
  var own = function(o,k) { return Object.prototype.hasOwnProperty.call(o,k); };
  function sanitize(value) {
    if (Array.isArray(value)) return value.map(sanitize);
    if (value && typeof value === 'object') {
      var safe = Object.create(null);
      Object.keys(value).forEach(function(k) { if (!excluded.test(k)) safe[k] = sanitize(value[k]); });
      return safe;
    }
    return value;
  }
  function isTetris(name) { return name === 'ArcadeTetris' || name === 'NtosTetris'; }
  // Restrict nested task payload to what the actual screen renders. No solutions or hidden fields.
  function visibleProblem(d) {
    var task = d.gameData, out = Object.create(null);
    if (d.screen !== 'game' || !task || typeof task !== 'object') return null;
    if (d.currentGame === 'math' && typeof task.question === 'string') out.question = task.question.slice(0,2048);
    if (d.currentGame === 'signal') {
      if (Array.isArray(task.sequence) && task.sequence.length <= 64 &&
          task.sequence.every(function(n){return typeof n==='number' && isFinite(n);})) out.sequence=task.sequence.slice();
      if (typeof task.hint==='string') out.hint=task.hint.slice(0,512);
    }
    if (d.currentGame === 'wires' && Array.isArray(task.pairs) && task.pairs.length <= 32)
      out.pairs=task.pairs.filter(function(p){return p&&typeof p.id==='number'&&isFinite(p.id)&&
        ['red','blue','green','yellow','purple','orange','cyan'].indexOf(p.color)>=0;})
        .map(function(p){return {id:p.id,color:p.color};});
    return out;
  }
  function queue(type, payload) {
    if (disabled) return;
    pending = { type: type, payload: payload, epoch: epoch };
    pump();
  }
  function snapshot() {
    // Capture a detached snapshot: subsequent game updates never mutate a queued body.
    var safe = sanitize(data);
    if (cfg.interface === 'ProblemComputer') {
      if (own(safe,'gameData')) safe.gameData=visibleProblem(safe);
      if (safe.screen !== 'result') {
        if (own(safe,'lastResult')) safe.lastResult=null;
        if (own(safe,'lastPoints')) safe.lastPoints=null;
        if (own(safe,'lastMessage')) safe.lastMessage=null;
      }
    }
    return {config: cfg, data: safe};
  }
  function pump() {
    if (disabled || inFlight || retryTimer || !pending) return;
    var next = pending; pending = null;
    if (next.type === 'update' && sentEpoch !== next.epoch) next.type = 'reset';
    if ((next.type === 'suspend' || next.type === 'close' || next.type === 'heartbeat') && sentEpoch !== next.epoch) return;
    var body = JSON.stringify({sourceId:'dreamseeker-cache',sessionId:settings.session,
      streamId:stream,sequence:++seq,eventType:next.type,payload:next.payload});
    if (body.length > 60000) { sentEpoch = -1; return; }
    inFlight = { body:body, event:next };
    transmit();
  }
  function retry() {
    if (disabled || retryTimer) return;
    retryTimer = setTimeout(function() { retryTimer = null; transmit(); }, delay);
    delay = Math.min(8000, delay * 2);
  }
  function transmit() {
    if (disabled || !inFlight) return;
    var current = inFlight;
    var controller = typeof AbortController === 'function' ? new AbortController() : null;
    var timeout = controller ? setTimeout(function() { controller.abort(); }, 5000) : null;
    var opts = {method:'POST',headers:{'Content-Type':'application/json','Authorization':'Bearer '+settings.key},
      body:current.body,credentials:'omit',cache:'no-store'};
    if (controller) opts.signal = controller.signal;
    fetch(settings.endpoint,opts).then(function(response) {
      if (timeout) clearTimeout(timeout);
      if (response.status === 429 || response.status >= 500) { retry(); return; }
      inFlight = null; delay = 250;
      if (response.ok) {
        if (current.event.type === 'reset') sentEpoch = current.event.epoch;
        if (current.event.type === 'close' || current.event.type === 'suspend') sentEpoch = -1;
      } else if (response.status === 409) {
        sentEpoch = -1;
        if (active) pending = {type:'reset',payload:snapshot(),epoch:epoch};
      } else if (response.status === 401 || response.status === 403) {
        disabled = true; pending = null; return;
      } else {
        sentEpoch = -1;
      }
      pump();
    }).catch(function() {
      if (timeout) clearTimeout(timeout);
      retry();
    });
  }
  function deactivate(type) {
    if (!active) return;
    active = false; cfg = null; data = Object.create(null);
    queue(type, {});
  }
  window.__interceptorTguiObserve = function(raw) {
    try {
      if (disabled) return;
      var message = typeof raw === 'string'
        ? (window.Byond && typeof window.Byond.parseJson === 'function' ? window.Byond.parseJson(raw) : JSON.parse(raw))
        : raw;
      if (!message) return;
      if (message.type === 'suspend' || message.type === 'close') { deactivate(message.type); return; }
      if (message.type !== 'update' || !message.payload) return;
      var p = message.payload, c = p.config || {};
      var name = typeof c.interface === 'string' ? c.interface : (cfg && cfg.interface);
      var key = c.window && typeof c.window.key === 'string' ? c.window.key : (cfg && cfg.window.key);
      if (!name || !key || !own(settings.fields,name)) { deactivate('suspend'); return; }
      var sameWindow = active && cfg && cfg.interface === name && cfg.window.key === key;
      if (!sameWindow) {
        epoch++; active = true; data = Object.create(null);
      }
      var status = typeof c.status === 'number' ? c.status : (sameWindow ? cfg.status : null);
      cfg = {interface:name,window:{key:key}};
      if (typeof status === 'number') cfg.status = status;
      var fields = settings.fields[name];
      var previousScreen=data.screen, previousGame=data.currentGame;
      var suppliedTask=false;
      [p.static_data,p.data].forEach(function(section) {
        if (!section || typeof section !== 'object' || Array.isArray(section)) return;
        if(own(section,'gameData'))suppliedTask=true;
        fields.forEach(function(k) {
          if (!(isTetris(name)&&k==='display') && !excluded.test(k) && own(section,k)) data[k] = sanitize(section[k]);
        });
      });
      if(name==='ProblemComputer'&&fields.indexOf('gameData')>=0&&
          (data.screen!=='game'||(!suppliedTask&&(previousScreen!==data.screen||previousGame!==data.currentGame))))data.gameData=null;
      // The Techweb UI hides research behind its lock screen. Never export that hidden view.
      if ((name === 'Techweb' || name === 'NtosTechweb') &&
          data.locked !== false && data.locked !== 0) {
        deactivate('suspend'); return;
      }
      queue('update',snapshot());
    } catch (_) { /* Diagnostics must never interfere with TGUI. */ }
  };
  var createActions = /*__INTERCEPTOR_ACTION_ADAPTER__*/null;
  if (settings.actions && typeof createActions === 'function') {
    createActions(settings,stream,function(allowPending) {
      if (!active || disabled || !cfg || cfg.status !== 2 || sentEpoch !== epoch ||
          (!allowPending && (inFlight || pending || retryTimer))) return null;
      return {epoch:epoch,sequence:seq,name:cfg.interface,key:cfg.window.key,data:data};
    });
  }
  setInterval(function() {
    if (active && !pending && !inFlight && !retryTimer)
      queue(sentEpoch === epoch ? 'heartbeat' : 'reset',sentEpoch === epoch ? {} : snapshot());
  },15000);
  // Sample only the rendered Canvas and visible statistics. No React internals.
  // Active and locked cells are intentionally not distinguished; ghost shading is omitted.
  var palette = {'0,240,240':'I','240,240,0':'O','160,0,240':'T','0,240,0':'S','240,0,0':'Z','0,0,240':'J','240,160,0':'L'};
  function pixel(pixels,offset) {
    return palette[pixels[offset]+','+pixels[offset+1]+','+pixels[offset+2]] || '.';
  }
  function visible(el) {
    return el && el.getClientRects().length > 0 &&
      window.getComputedStyle(el).visibility === 'visible' &&
      window.getComputedStyle(el).display !== 'none';
  }
  function readTetris() {
    if (typeof document === 'undefined' || document.visibilityState === 'hidden') return null;
    var canvas=document.querySelectorAll('.ArcadeTetris__canvas');
    var preview=document.querySelectorAll('.ArcadeTetris__preview');
    if(canvas.length!==1||preview.length!==1||!visible(canvas[0])||!visible(preview[0]))return null;
    var c=canvas[0], p=preview[0], cell=c.width/10;
    if((cell!==20&&cell!==22)||c.height!==20*cell||
        !((p.width===80&&p.height===50)||(p.width===70&&p.height===45)))return null;
    var pixels=c.getContext('2d').getImageData(0,0,c.width,c.height).data;
    var rows=[];
    for(var r=0;r<20;r++){
      var row='';
      for(var col=0;col<10;col++)row+=pixel(pixels,4*((r*cell+Math.floor(cell/2))*c.width+col*cell+Math.floor(cell/2)));
      rows.push(row);
    }
    var pp=p.getContext('2d').getImageData(0,0,p.width,p.height).data, next=null;
    for(var i=0;i<pp.length;i+=4){var symbol=pixel(pp,i);if(symbol!=='.'){if(next&&next!==symbol)return null;next=symbol;}}
    var stats=Object.create(null), nodes=document.querySelectorAll('.ArcadeTetris__stat');
    Array.prototype.forEach.call(nodes,function(el){
      if(!visible(el)||el.children.length<2)return;
      var label=el.children[0].textContent.trim(), raw=el.children[1].textContent.trim();
      if(/^\d{1,10}$/.test(raw))stats[label]=Number(raw);
    });
    if(!own(stats,'Счёт')||!own(stats,'Уровень')||!own(stats,'Линии'))return null;
    var overlays=Array.prototype.filter.call(document.querySelectorAll('.ArcadeTetris__overlay'),visible);
    var overlay=overlays.map(function(el){return el.textContent;}).join(' ');
    return {board:rows,nextPiece:next,score:stats['Счёт'],level:stats['Уровень'],lines:stats['Линии'],
      paused:overlay.indexOf('ПАУЗА')>=0,gameOver:overlay.indexOf('ИГРА ОКОНЧЕНА')>=0};
  }
  setInterval(function(){
    if(!active||disabled||!cfg||!isTetris(cfg.interface)||settings.fields[cfg.interface].indexOf('display')<0)return;
    try {
      var display=readTetris();
      if(JSON.stringify(data.display)===JSON.stringify(display))return;
      data.display=display;
      queue('update',snapshot());
    }catch(_){if(data.display){data.display=null;queue('update',snapshot());}}
  },50);
  if (typeof window.addEventListener === 'function')
    window.addEventListener('pagehide',function() { deactivate('close'); });
})(/*__INTERCEPTOR_CONFIG__*/null);
