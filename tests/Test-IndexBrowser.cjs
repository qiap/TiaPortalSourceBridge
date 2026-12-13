'use strict';
const assert=require('node:assert/strict');
const fixture=require('./workbench-fixture.cjs');
(async()=>{
  const row=(id,name)=>({id:String(id),owner:'PLC',name,state:'ready',kind:'plc.block',language:'LAD',group:'OP100/工艺/上料',unit_name:'Unit'});
  let finish;
  const f=await fixture(async({route,query,body})=>{
    if(route==='/api/index/search'){
      if(query.q==='late')return new Promise(resolve=>{finish=()=>resolve([row(9,'Previous')]);});
      if(query.q==='none')return [];
      if(query.q==='load')return [row(1,'Place'),{...row(2,'Elsewhere'),owner:'PLC2'},
        {...row(3,'未缓存成员'),kind:'plc.type',state:'catalog_only'}];
      return Array.from({length:150},(_,i)=>row(i,'Line_'+i+'<img src=x>'+('长名称'.repeat(8))));
    }
    if(route==='/api/io/workbench/block-read')return {ok:true,source_kind:body.read_mode==='live'?'live_export':'index_cache',xml:'<Document>读回</Document>'};
  });
  const p=f.page;
  p.setDefaultTimeout(5000);
  try {
    await p.evaluate(()=>switchTab('index'));
    await p.waitForSelector('#indexLookup .ix-leaf');
    assert.equal(await p.locator('#indexLookup .ix-leaf').count(),150);
    assert.match(await p.textContent('#indexLookup .ix-info'),/前 150/);
    assert.equal(await p.locator('#indexLookup img').count(),0);
    await p.locator('#ixExpand').click();
    assert.equal(await p.locator('#indexLookup .ix-leaf:visible').count(),0);
    await p.locator('#ixExpand').click();
    await p.fill('#indexSearchInput','late');
    await p.waitForRequest(r=>r.url().includes('/api/index/search?q=late'));
    await p.fill('#indexSearchInput','load');
    await p.getByRole('button',{name:'Place',exact:true}).click();
    await p.locator('#blockReadBody').getByText(/本地源码快照/).waitFor();
    finish();
    await p.selectOption('#blockReadMode','live');
    await p.locator('#blockReadBody').getByText(/实时工程读取/).waitFor();
    assert.equal(f.calls.filter(c=>c.route.endsWith('block-read')).length,2);
    await p.click('#ixTableMode');
    await p.locator('#indexLookup thead').waitFor();
    await p.getByRole('button',{name:'Elsewhere'}).click();
    assert.match(await p.textContent('#blockReadNotice'),/PLC2/);
    assert.equal(f.calls.filter(c=>c.route.endsWith('block-read')).length,2);
    await p.getByRole('button',{name:/查看索引信息 未缓存成员/}).click();
    assert.match(await p.textContent('.ix-meta'),/声明快照/);
    await p.click('#ixTreeMode');
    assert.equal(await p.locator('#indexLookup .ix-leaf').count(),3);
    await p.fill('#indexSearchInput','none');
    await p.locator('.ix-status').getByText(/没有符合/).waitFor();
    await p.fill('#indexSearchInput','');
    await p.waitForSelector('#indexLookup .ix-leaf');
    for(const width of [390,768,1024,1366]){
      await p.setViewportSize({width,height:860});
      assert.ok(await p.evaluate(()=>{
        const card=document.querySelector('#indexLookup');
        const name=card.querySelector('.ix-link');
        return card.scrollWidth<=card.clientWidth+1 && name.getBoundingClientRect().width>60;
      }),'project tree layout at '+width);
    }
    assert.deepEqual(f.errors,[]);
    console.log('PASS: indexed tree limit, collapse, table, source labels, stale replies, isolated PLC, 4 widths.');
  } finally {await f.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
