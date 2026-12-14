const {test}=require('node:test');
const assert=require('node:assert/strict');
const {StateModel,identity,rows,SseParser}=require('../Host/Dashboard/model.js');
const snap=(revision,data={},status='active',streamId='a',generation=1)=>({identity:{sourceId:'demo',sessionId:'session',streamId},revision,generation,status,data});
const baseline=(m,s)=>{m.apply({kind:'reset',revision:s.revision});m.apply({kind:'snapshot',revision:s.revision,snapshot:s});m.apply({kind:'ready',revision:s.revision});};
test('atomic baseline and sequential changes',()=>{
  const m=new StateModel(),s=snap(3,{x:1});
  m.apply({kind:'reset',revision:3});m.apply({kind:'snapshot',revision:3,snapshot:s});
  assert.equal(m.current.size,0);assert.equal(m.ready,false);
  m.apply({kind:'ready',revision:3});assert.equal(m.current.size,1);
  m.apply({kind:'change',revision:4,snapshot:snap(4,{x:2})});
  assert.equal(m.current.get(identity(s)).data.x,2);assert.equal(m.records(identity(s)).length,2);
  assert.throws(()=>m.apply({kind:'change',revision:6,snapshot:snap(6)}),/sequence/);
  assert.equal(m.current.size,0);assert.equal(m.ready,false);
});
test('reconnect discards prior history and closed entries are retained only within limits',()=>{
  const m=new StateModel(2,4);baseline(m,snap(1));
  for(let n=2;n<10;n++)m.apply({kind:'change',revision:n,snapshot:snap(n)});
  assert.equal(m.records(identity(snap(1))).length,2);
  m.apply({kind:'change',revision:10,snapshot:snap(10,{},'closed')});
  assert.equal(m.current.get(identity(snap(1))).status,'closed');
  baseline(m,snap(1,{},'active','new'));assert.equal(m.current.size,1);assert.equal(m.records(identity(snap(1))).length,0);
});
test('diff and search use escaped JSON paths and distinguish null from missing',()=>{
  const result=rows({'a/b':2,x:null,arr:[1]}, {'a/b':1,y:null,arr:[1]},true);
  assert.deepEqual(result.rows.map(r=>[r.path,r.kind]),[['/a~1b','changed'],['/x','added'],['/y','removed']]);
  assert.equal(rows({foo:{bar:'sample'}},null,false,'SAMPLE').rows[0].path,'/foo/bar');
  assert.equal(rows({a:1,b:2},null,false,'',1).truncated,true);
});
test('SSE parser handles split chunks, CRLF and multiple frames',()=>{
  const received=[],p=new SseParser(x=>received.push(x));
  p.push('data: {"kind":"re');p.push('set","revision":0}\r\n\r\n: comment\ndata: {"kind":"ready",\ndata: "revision":0}\n\n');
  assert.deepEqual(received,[{kind:'reset',revision:0},{kind:'ready',revision:0}]);
  assert.throws(()=>new SseParser(()=>{},8).push('data: 123456789'),/large/);
});

const {moduleGroups}=require('../Host/Dashboard/settings.js');
test('module toggles use only authorized interface aliases and retain partial state',()=>{
  const modules=[{id:'games',description:'Games',datasets:[{interfaces:['ArcadeTetris','NtosTetris']},{interfaces:['ProblemComputer','ArcadeTetris']}]},{id:'navigation',description:'Navigation',datasets:[{interfaces:['Gps']}]}];
  const groups=moduleGroups(modules,{authorizedInterfaces:['ArcadeTetris','ProblemComputer'],enabledInterfaces:['ProblemComputer']});
  assert.deepEqual(groups[0].names,['ArcadeTetris','NtosTetris','ProblemComputer']);
  assert.deepEqual(groups[0].allowed,['ArcadeTetris','ProblemComputer']);
  assert.deepEqual(groups[0].selected,['ProblemComputer']);
  assert.deepEqual(groups[1].allowed,[]);
  assert.deepEqual(groups[1].selected,[]);
});

test('new interface selection requires only the exact additional authorization',()=>{
  const {newlyAuthorized}=require('../Host/Dashboard/settings.js');
  assert.deepEqual(newlyAuthorized(['Gps','ProblemComputer','ArcadeTetris','ProblemComputer'],['Gps']),['ArcadeTetris','ProblemComputer']);
  assert.deepEqual(newlyAuthorized(['Gps'],['Gps','PowerMonitor']),[]);
});
