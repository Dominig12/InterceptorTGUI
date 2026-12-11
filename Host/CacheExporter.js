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
  function queue(type, payload) {
    if (disabled) return;
    pending = { type: type, payload: payload, epoch: epoch };
    pump();
  }
  function snapshot() {
    // Capture a detached snapshot: subsequent game updates never mutate a queued body.
    return {config: cfg, data: sanitize(data)};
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
      [p.static_data,p.data].forEach(function(section) {
        if (!section || typeof section !== 'object' || Array.isArray(section)) return;
        fields.forEach(function(k) {
          if (!excluded.test(k) && own(section,k)) data[k] = sanitize(section[k]);
        });
      });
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
    createActions(settings,stream,function() {
      if (!active || disabled || !cfg || cfg.status !== 2 || sentEpoch !== epoch ||
          inFlight || pending || retryTimer) return null;
      return {epoch:epoch,sequence:seq,name:cfg.interface,key:cfg.window.key,data:data};
    });
  }
  setInterval(function() {
    if (active && !pending && !inFlight && !retryTimer)
      queue(sentEpoch === epoch ? 'heartbeat' : 'reset',sentEpoch === epoch ? {} : snapshot());
  },15000);
  if (typeof window.addEventListener === 'function')
    window.addEventListener('pagehide',function() { deactivate('close'); });
})(/*__INTERCEPTOR_CONFIG__*/null);
