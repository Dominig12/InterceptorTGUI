const {test}=require('node:test');
const assert=require('node:assert/strict');
const {DatasetCache,identity}=require('../Host/Dashboard/dataset-model.js');
const def={module:'navigation',name:'gps',schemaVersion:1};
const id={sourceId:'demo',sessionId:'s',streamId:'w'};
const rec=(revision,extra={})=>({...def,identity:id,generation:1,revision,value:{tag:'test'},...extra});
const baseline=c=>{c.apply({kind:'reset',revision:5});c.apply({kind:'snapshot',revision:3,dataset:rec(3)});c.apply({kind:'ready',revision:5});};
test('atomic baseline and sparse global revisions',()=>{
  const c=new DatasetCache(def);
  c.apply({kind:'reset',revision:5});c.apply({kind:'snapshot',revision:3,dataset:rec(3)});
  assert.equal(c.current.size,0);assert.equal(c.ready,false);
  c.apply({kind:'ready',revision:5});assert.equal(c.ready,true);
  c.apply({kind:'upsert',revision:8,dataset:rec(8,{value:{tag:null}})});
  assert.equal(c.current.get(identity(id)).value.tag,null);
  c.apply({kind:'remove',revision:10,identity:id});assert.equal(c.current.size,0);
});
test('reconnect discards previous instances',()=>{
  const c=new DatasetCache(def);baseline(c);
  c.apply({kind:'disconnected',revision:0});assert.equal(c.ready,false);assert.equal(c.current.size,0);
  c.apply({kind:'reset',revision:1});c.apply({kind:'ready',revision:1});assert.equal(c.current.size,0);
});
test('schema mismatch and invalid sequence invalidate cache',()=>{
  const c=new DatasetCache(def);baseline(c);
  assert.throws(()=>c.apply({kind:'upsert',revision:6,dataset:rec(6,{schemaVersion:2})}),/schema/);
  assert.equal(c.ready,false);baseline(c);
  assert.throws(()=>c.apply({kind:'upsert',revision:4,dataset:rec(4)}),/sequence/);
  assert.equal(c.current.size,0);baseline(c);
  assert.throws(()=>c.apply({kind:'remove',revision:6,identity:{...id,streamId:'unknown'}}),/sequence/);
  assert.equal(c.ready,false);
});
