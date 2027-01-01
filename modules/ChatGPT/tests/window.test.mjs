import assert from 'node:assert/strict';
import test from 'node:test';
import {observe} from '../scripts/cua-window.mjs';
const a={app:'one',id:1,title:'target'}, b={app:'two',id:2,title:'other'};
function client() {
  return {wins:[b,a], shots:0, active:0,
    async list_windows(){return this.wins},
    async get_window({id}){return this.wins.find(w=>w.id===id)},
    async activate_window(){this.active++;this.wins=[a,b]},
    async get_window_state({window,include_screenshot,include_text}){
      assert.equal(include_text,true);
      if(include_screenshot)this.shots++;
      if(this.race)this.wins=[b,a];
      return {window,accessibility:{tree:'ok'},screenshots:include_screenshot?[{id:1}]:[]}
    }
  }
}
test('text and background capture never steal focus',async()=>{
  const c=client();
  assert.equal((await observe(c,a)).capture,'text');
  assert.equal((await observe(c,a,{screenshot:true})).capture,'not-front');
  assert.equal(c.shots+c.active,0);
});
test('explicit activation then capture',async()=>{
  const c=client();
  assert.equal((await observe(c,a,{screenshot:true,activate:true})).capture,'check-visually');
  assert.equal(c.shots,1);
});
test('pinned overlay still blocks capture',async()=>{
  const c=client();c.activate_window=async()=>{};
  assert.equal((await observe(c,a,{screenshot:true,activate:true})).capture,'not-front');
  assert.equal(c.shots,0);
});
test('reject reused, ambiguous or empty identities',async()=>{
  const c=client();c.wins=[a,{...b,title:a.title}];
  for(const s of [{title:a.title},{},{id:9},{id:1,app:b.app}])await assert.rejects(()=>observe(c,s));
  c.get_window=async()=>b;
  await assert.rejects(()=>observe(c,a));
});
test('invalidate raced images',async()=>{
  const c=client();c.race=true;
  await assert.rejects(()=>observe(c,a,{screenshot:true,activate:true}),/Discard/);
});
test('unsupported API identity or non-boolean options prevent activation',async()=>{
  const c=client();
  c.wins=[{app:'one',title:a.title}];
  await assert.rejects(()=>observe(c,{title:a.title},{screenshot:true,activate:true}));
  await assert.rejects(()=>observe(c,a,{screenshot:true,activate:'false'}));
  assert.equal(c.shots+c.active,0);
});
