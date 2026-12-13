const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const script = fs.readFileSync('Host/CacheExporter.js','utf8');
const settings = {endpoint:'http://127.0.0.1:5000/api/v1/capture',key:'test',session:'test-session',
  fields:{Gps:['tag','currentCoords','signals']}};
function setup(configuration=settings, document=undefined) {
  const calls = [], timers = [], handlers = {};
  const window = {Byond:{parseJson:JSON.parse},addEventListener:(name,fn)=>handlers[name]=fn,
    getComputedStyle:()=>({visibility:'visible',display:'block'})};
  let responder = () => Promise.resolve({ok:true,status:200});
  const context = vm.createContext({window,document,fetch:(url,opts)=>{
    calls.push({url,headers:opts.headers,body:JSON.parse(opts.body)});
    return responder();
  },setInterval:fn=>timers.push(fn),setTimeout,clearTimeout});
  vm.runInContext(script.replace('/*__INTERCEPTOR_CONFIG__*/null',JSON.stringify(configuration)),context);
  return {calls,timers,handlers,observe:window.__interceptorTguiObserve,respond:fn=>responder=fn};
}
const flush = () => new Promise(resolve=>setImmediate(resolve));
const update = (data, name='Gps',key='g1') => ({type:'update',payload:{
  config:{interface:name,window:{key},client:{computer_id:'private'}},data}});
test('initial, partial, ignored fields, lifecycle and heartbeat',async()=>{
  const s=setup();
  s.observe(JSON.stringify(update({tag:'A',currentCoords:'1, 2, 1',token:'private',signals:[{tag:'x',token:'private'}]})));
  await flush();
  assert.equal(s.calls[0].body.eventType,'reset');
  assert.equal(s.calls[0].body.payload.config.client,undefined);
  assert.equal(s.calls[0].body.payload.data.token,undefined);
  assert.equal(s.calls[0].body.payload.data.signals[0].token,undefined);
  s.observe(update({currentCoords:'2, 2, 1'})); await flush();
  assert.equal(s.calls[1].body.payload.data.tag,'A');
  assert.equal(s.calls[1].body.eventType,'update');
  s.timers[0](); await flush();
  assert.equal(s.calls[2].body.eventType,'heartbeat');
  s.observe({type:'suspend'}); await flush();
  assert.equal(s.calls[3].body.eventType,'suspend');
  s.observe(update({currentCoords:'3, 2, 1'},'Gps','g2')); await flush();
  assert.equal(s.calls[4].body.eventType,'reset');
  assert.equal(s.calls[4].body.payload.data.tag,undefined);
  s.observe(update({tag:'hidden'},'Unapproved')); await flush();
  assert.equal(s.calls[5].body.eventType,'suspend');
  assert.equal(s.calls.length,6);
});
test('coalescing retains final state while request is pending',async()=>{
  const s=setup(); let release;
  s.respond(()=>new Promise(r=>release=r));
  s.observe(update({tag:'A'}));
  s.observe(update({currentCoords:'1, 1, 1'}));
  s.observe(update({currentCoords:'2, 1, 1'}));
  assert.equal(s.calls.length,1);
  s.respond(()=>Promise.resolve({ok:true,status:200}));
  release({ok:true,status:200}); await flush();
  assert.equal(s.calls.length,2);
  assert.equal(s.calls[1].body.payload.data.tag,'A');
  assert.equal(s.calls[1].body.payload.data.currentCoords,'2, 1, 1');
});
test('conflict resynchronizes with a reset',async()=>{
  const s=setup(); let n=0;
  s.respond(()=>Promise.resolve(++n===2?{ok:false,status:409}:{ok:true,status:200}));
  s.observe(update({tag:'A'})); await flush();
  s.observe(update({currentCoords:'2, 1, 1'})); await flush(); await flush();
  assert.equal(s.calls[2].body.eventType,'reset');
  assert.equal(s.calls[2].body.payload.data.tag,'A');
});

test('techweb visible fields, lock lifecycle and unlock reset',async()=>{
  const s=setup({...settings,fields:{Techweb:['locked','points','points_last_tick','nodes','researchable']}});
  s.observe({type:'update',payload:{config:{interface:'Techweb',window:{key:'t1'}},
    static_data:{static_data:{node_cache:{secret:{name:'not exported'}}},researchable:1},
    data:{locked:0,points:{'General Research':100},nodes:[{id:'demo',tier:1}]}}});
  await flush();
  assert.equal(s.calls.length,1);
  assert.equal(s.calls[0].body.eventType,'reset');
  assert.equal(s.calls[0].body.payload.data.static_data,undefined);
  assert.equal(s.calls[0].body.payload.data.points['General Research'],100);
  s.observe(update({points:{'General Research':200}},'Techweb','t1'));await flush();
  assert.equal(s.calls[1].body.payload.data.locked,0);
  s.observe(update({locked:1,points:{'General Research':300}},'Techweb','t1'));await flush();
  assert.equal(s.calls[2].body.eventType,'suspend');
  assert.deepEqual(s.calls[2].body.payload,{});
  s.observe(update({locked:1,points:{'General Research':400}},'Techweb','t1'));await flush();
  assert.equal(s.calls.length,3);
  s.observe(update({locked:0,points:{'General Research':500}},'Techweb','t1'));await flush();
  assert.equal(s.calls[3].body.eventType,'reset');
  assert.equal(s.calls[3].body.payload.data.nodes,undefined);
});

test('problem computer exports only visible task fields',async()=>{
  const s=setup({...settings,fields:{ProblemComputer:['screen','currentGame','gameData','lastMessage']}});
  s.observe(update({screen:'game',currentGame:'math',gameData:{question:'1+1',answer:2},lastMessage:'old'},'ProblemComputer'));
  await flush();
  assert.deepEqual(s.calls[0].body.payload.data.gameData,{question:'1+1'});
  assert.equal(s.calls[0].body.payload.data.lastMessage,null);
  s.observe(update({screen:'menu'},'ProblemComputer')); await flush();
  assert.equal(s.calls[1].body.payload.data.gameData,null);
});

test('Tetris sampler reads visible solid cells and preview, not backend display',async()=>{
  const canvas=(width,height,colors)=>{
    const data=new Uint8ClampedArray(width*height*4);
    for(const [x,y,r,g,b] of colors){data.set([r,g,b,255],4*(y*width+x));}
    return {width,height,getClientRects:()=>[{}],getContext:()=>({getImageData:()=>({data})})};
  };
  const board=canvas(220,440,[[11,11,0,240,240],[33,11,240,240,0],[55,11,50,60,70]]);
  const preview=canvas(80,50,[[20,20,160,0,240]]);
  const stats=[['Счёт','20'],['Уровень','1'],['Линии','0']].map(([label,value])=>({
    children:[{textContent:label},{textContent:value}],getClientRects:()=>[{}]}));
  const document={visibilityState:'visible',querySelectorAll:s=>({
    '.ArcadeTetris__canvas':[board],'.ArcadeTetris__preview':[preview],'.ArcadeTetris__stat':stats,'.ArcadeTetris__overlay':[]
  })[s]||[]};
  const s=setup({...settings,fields:{ArcadeTetris:['personal_best','display']}},document);
  s.observe(update({personal_best:900,display:{score:99999}},'ArcadeTetris'));await flush();
  assert.equal(s.calls[0].body.payload.data.display,undefined);
  s.timers[1]();await flush();
  const d=s.calls[1].body.payload.data.display;
  assert.equal(d.board.length,20);assert.equal(d.board[0],'IO........');
  assert.equal(d.nextPiece,'T');assert.equal(d.score,20);
  s.timers[1]();await flush();assert.equal(s.calls.length,2);
  document.visibilityState='hidden';s.timers[1]();await flush();
  assert.equal(s.calls[2].body.payload.data.display,null);
});
