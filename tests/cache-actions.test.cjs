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

function tetrisFixture(name='ArcadeTetris',override={}){
  const fixed='.'.repeat(200),active=[13,14,15,16];
  const s=fixture('move_sequence',{fixed,active,kind:'I',keys:'LD',landing:[192,193,194,195],...override},
    {interfaceName:name,data:{display:{paused:false,gameOver:false,score:0,lines:0}}});
  s.title.textContent='Управление';s.control.textContent='Пауза';
  let cells=active.slice(),score=0;
  const pixels=new Uint8ClampedArray(200*20*20*4);
  const canvas={...s.control,width:200,height:400,getContext:()=>({getImageData:()=>{
    pixels.fill(0);
    for(const n of cells){const i=4*((Math.floor(n/10)*20+10)*200+(n%10)*20+10);pixels[i+1]=240;pixels[i+2]=240;}
    return {data:pixels};
  }})};
  const stat=(label,value)=>({...s.control,children:[{textContent:label},{textContent:String(value)}]});
  s.document.querySelectorAll=selector=>selector==='.ArcadeTetris__canvas'?[canvas]:
    selector==='.ArcadeTetris__stat'?[stat('Счёт',score),stat('Линии',0)]:[s.title];
  s.document.dispatchEvent=e=>{
    s.events.push(e.key);
    if(e.key==='ArrowLeft')cells=cells.map(n=>n-1);
    if(e.key===' ')cells=[192,193,194,195];
  };
  return {...s,advanceScore:()=>score=20};
}
test('guarded placement tolerates a newer capture revision for the same visible piece',async()=>{
  for(const name of ['ArcadeTetris','NtosTetris']){
    const s=tetrisFixture(name);
    s.tick();s.stale();s.reply();await flush();
    assert.deepEqual(s.events,['ArrowLeft',' ']);
    assert.equal(s.calls[1].body.state,'dispatched');
  }
});
test('guarded placement rejects a different turn or closed window',async()=>{
  for(const change of ['advanceScore','close']){
    const s=tetrisFixture();s.tick();s[change]();s.reply();await flush();
    assert.equal(s.events.length,0);assert.equal(s.calls[1].body.state,'rejected');
  }
});

test('guarded placement rejects malformed coordinate arrays and extra parameters',async()=>{
  for(const override of [{active:'13,14,15,16'},{landing:[192,193,194,194]},{landing:[192,193,194,200]},{extra:true}]){
    const s=tetrisFixture('ArcadeTetris',override);
    s.tick();s.reply();await flush();
    assert.deepEqual(s.events,[]);
    assert.equal(s.calls[1].body.state,'rejected');
  }
});

test('chemistry accepts equivalent recent and category buttons for a unique reagent',async()=>{
  const s=fixture('dispense',{reagent:'oxygen'},{interfaceName:'ChemDispenser',data:{isBeakerLoaded:1,recordingRecipe:null,chemicals:[{id:'oxygen',title:'Oxygen'}]}});
  s.control.textContent='Oxygen';
  const recent={...s.control,click:()=>s.events.push('recent')};
  const tab={...s.control,textContent:'Реагенты (1)'};
  s.document.querySelectorAll=selector=>selector==='.Tabs__Tab.Tab--selected'?[tab]:[s.control,recent];
  s.tick();s.reply();await flush();
  assert.equal(s.events.length,1);assert.equal(s.calls[1].body.state,'dispatched');
});
test('chemistry rejects ambiguous reagent names, missing controls and stale snapshots',async()=>{
  for(const kind of ['ambiguous','missing','stale','recipe-tab']){
    const chemicals=[{id:'oxygen',title:'Oxygen'}];
    if(kind==='ambiguous')chemicals.push({id:'another',title:'Oxygen'});
    const s=fixture('dispense',{reagent:'oxygen'},{interfaceName:'ChemDispenser',data:{isBeakerLoaded:1,recordingRecipe:null,chemicals}});
    s.control.textContent='Oxygen';
    const tab={...s.control,textContent:kind==='recipe-tab'?'Рецепты (1)':'Реагенты (1)'};
    s.document.querySelectorAll=selector=>selector==='.Tabs__Tab.Tab--selected'?[tab]:kind==='missing'?[]:[s.control];
    s.tick();if(kind==='stale')s.stale();s.reply();await flush();
    assert.equal(s.events.length,0);assert.equal(s.calls[1].body.state,'rejected');
    assert.equal(s.calls[1].body.detail,kind==='stale'?'capture_changed':(kind==='missing'||kind==='recipe-tab')?'control_unavailable':'local_validation');
  }
});
