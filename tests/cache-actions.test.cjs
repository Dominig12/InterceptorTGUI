const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs');
const vm=require('node:vm');
const source=fs.readFileSync('Host/CacheActions.js','utf8');
const flush=()=>new Promise(r=>setImmediate(r));
function fixture(action,parameters,options={}){
  const events=[],calls=[],timers=[];
  let state={epoch:1,sequence:1,name:options.interfaceName||'Telesci',key:'telepad',data:options.data||{telepad:1,crystals:2,inserted_gps:1,power_possible:[[5,2],[10,1],[100,0]]}};
  let reply;
  const control={isConnected:true,tagName:'DIV',textContent:'10',getClientRects:()=>[{}],getAttribute:()=>null,
    classList:{contains:()=>false},querySelector:()=>null,click:()=>events.push('click')};
  const container={querySelectorAll:()=>[control]};
  const title={...control,textContent:'Set Power',closest:()=>container};
  const document={visibilityState:'visible',activeElement:null,querySelectorAll:()=>[title]};
  const window={getComputedStyle:el=>({visibility:'visible',display:el.hidden?'none':'block'}),
    __store__:{getState:()=>({backend:{config:{interface:state.name,status:2,window:{key:'telepad'}}}})}};
  class Event { constructor(type,props){this.type=type;Object.assign(this,props);} }
  const command={id:'one',sequence:1,interfaceName:state.name,windowKey:'telepad',action,parameters,
    expiresAt:new Date(Date.now()+10000).toISOString(),...options};
  const context=vm.createContext({window,document,MouseEvent:Event,KeyboardEvent:Event,setInterval:fn=>timers.push(fn),setTimeout,clearTimeout,
    fetch:(url,opts)=>{
      calls.push({url,body:JSON.parse(opts.body)});
      return url.endsWith('/poll')?new Promise(r=>reply=()=>r({ok:true,status:200,json:()=>Promise.resolve(command)})):
        Promise.resolve({ok:true,status:204});
    }});
  vm.runInContext(source,context)({endpoint:'http://127.0.0.1:5000/api/v1/capture',key:'capture',session:'session'},'stream',()=>state);
  return {events,calls,tick:()=>timers[0](),reply:()=>reply(),close:()=>state=null,
    stale:()=>state={...state,sequence:2},control,document,title,window,container};
}
test('visible power button and delivery report',async()=>{
  const s=fixture('set_power',{power:10});s.tick();s.reply();await flush();
  assert.deepEqual(s.events,['click']);assert.equal(s.calls[1].body.state,'dispatched');
});
test('unavailable power and unknown action cannot click',async()=>{
  for(const [action,p] of [['set_power',{power:100}],['rawTopic',{}],['set_power',{power:10,extra:1}]]){
    const s=fixture(action,p);s.tick();s.reply();await flush();
    assert.equal(s.events.length,0);assert.equal(s.calls[1].body.state,'rejected');
  }
});
test('stale, closed and expired deliveries cannot click',async()=>{
  for(const change of ['close','stale','expire']){
    const s=fixture('set_power',{power:10},change==='expire'?{expiresAt:'2000-01-01T00:00:00Z'}:{});
    s.tick();if(change!=='expire')s[change]();s.reply();await flush();
    assert.equal(s.events.length,0);assert.equal(s.calls[1].body.state,'rejected');
  }
});
test('disabled or missing DOM control fails closed',async()=>{
  const s=fixture('set_power',{power:10});s.control.getAttribute=()=> 'true';
  s.tick();s.reply();await flush();
  assert.equal(s.events.length,0);assert.equal(s.calls[1].body.state,'rejected');
});

test('numeric input is entered through visible slider edit handler',async()=>{
  const s=fixture('setAngle',{ref:60});
  s.title.textContent='Set Elevation';
  const input={...s.control,tagName:'INPUT',hidden:true,value:'45',
    getClientRects:()=>input.hidden?[]:[{}],
    dispatchEvent:e=>s.events.push(e.key+':'+input.value)};
  const slider={...s.control,querySelector:()=>input,getBoundingClientRect:()=>({left:0,top:0}),
    dispatchEvent:e=>s.events.push(e.type)};
  s.container.querySelectorAll=()=>[slider];
  s.document.dispatchEvent=e=>{s.events.push(e.type);input.hidden=false;s.document.activeElement=input;};
  s.tick();s.reply();
  await new Promise(r=>setTimeout(r,140));await flush();
  assert.deepEqual(s.events,['mousedown','mouseup','Enter:60']);
  assert.equal(s.calls[1].body.state,'dispatched');
});
test('rendered backend state must match the capture snapshot',async()=>{
  const s=fixture('set_power',{power:10});
  s.window.__store__.getState=()=>({backend:{suspended:true,config:{status:2,interface:'Telesci',window:{key:'telepad'}}}});
  s.tick();await flush();
  assert.equal(s.calls.length,0);
});

test('problem navigation only invokes visible button',async()=>{
  const s=fixture('back_to_menu',{}, {interfaceName:'ProblemComputer',data:{screen:'game'}});
  s.control.textContent='Назад в меню';s.document.querySelectorAll=()=>[s.control];
  s.tick();s.reply();await flush();
  assert.deepEqual(s.events,['click']);assert.equal(s.calls[1].body.state,'dispatched');
});
