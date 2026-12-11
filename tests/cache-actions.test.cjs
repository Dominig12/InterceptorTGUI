const {test}=require('node:test');
const assert=require('node:assert/strict');
const fs=require('node:fs');
const vm=require('node:vm');
const source=fs.readFileSync('Host/CacheActions.js','utf8');
const flush=()=>new Promise(r=>setImmediate(r));
function fixture(action,parameters,options={}){
  const events=[],calls=[],timers=[];
  let state={epoch:1,sequence:1,name:'Telesci',key:'telepad',data:{telepad:1,crystals:2,inserted_gps:1,power_possible:[[5,2],[10,1],[100,0]]}};
  let reply;
  const control={isConnected:true,tagName:'DIV',textContent:'10',getClientRects:()=>[{}],getAttribute:()=>null,
    classList:{contains:()=>false},querySelector:()=>null,click:()=>events.push('click')};
  const container={querySelectorAll:()=>[control]};
  const title={...control,textContent:'Set Power',closest:()=>container};
  const document={visibilityState:'visible',activeElement:null,querySelectorAll:()=>[title]};
  const window={getComputedStyle:()=>({visibility:'visible',display:'block'})};
  const command={id:'one',sequence:1,interfaceName:'Telesci',windowKey:'telepad',action,parameters,
    expiresAt:new Date(Date.now()+10000).toISOString(),...options};
  const context=vm.createContext({window,document,setInterval:fn=>timers.push(fn),setTimeout,clearTimeout,
    fetch:(url,opts)=>{
      calls.push({url,body:JSON.parse(opts.body)});
      return url.endsWith('/poll')?new Promise(r=>reply=()=>r({ok:true,status:200,json:()=>Promise.resolve(command)})):
        Promise.resolve({ok:true,status:204});
    }});
  vm.runInContext(source,context)({endpoint:'http://127.0.0.1:5000/api/v1/capture',key:'capture',session:'session'},'stream',()=>state);
  return {events,calls,tick:()=>timers[0](),reply:()=>reply(),close:()=>state=null,
    stale:()=>state={...state,sequence:2},control,document,title};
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
