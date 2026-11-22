'use strict';
const assert=require('node:assert/strict');
const fixture=require('./workbench-fixture.cjs');
async function test(){
  let pref={language:'project',placement:'project',revision:''},conflict=false;
  const f=await fixture(({route,body})=>{
    if(route!=='/api/io/programming-preferences')return;
    if(body.language){
      if(conflict)return {status:409,json:{error:'偏好已在其他窗口更新'}};
      pref={language:body.language==='S7-SCL'?'SCL':body.language,placement:body.placement,revision:'v1'};
      return {preferences:pref};
    }
    return {preferences:pref,version:'V17',sdk_available:true,warnings:[],
      choices:[{id:'GRAPH',in_sdk:true,in_project:true},{id:'SCL',in_sdk:true,in_project:false},{id:'CFC',in_sdk:true,in_project:false}]};
  });
  try{
    const page=f.page,panel=page.locator('#programmingPreferences');
    await panel.getByText('配置默认语言与程序位置',{exact:true}).click();
    const language=page.getByLabel('默认编程语言'),placement=page.getByLabel('新逻辑的位置');
    await language.selectOption('GRAPH');
    assert.match(await language.locator('option:checked').textContent(),/工程已见/);
    await placement.selectOption('fb_ob');
    await panel.getByRole('button',{name:'保存偏好'}).click();
    await panel.getByRole('status').getByText('已保存。',{exact:false}).waitFor();
    assert.deepEqual(pref,{language:'GRAPH',placement:'fb_ob',revision:'v1'});
    await language.selectOption('custom');await page.getByLabel('原生语言标识').fill('S7-SCL');
    await panel.getByRole('button',{name:'保存偏好'}).click();
    await page.waitForFunction(()=>document.querySelector('#programmingPreferences select').value==='SCL');
    conflict=true;await placement.selectOption('main_ob1');
    await panel.getByRole('button',{name:'保存偏好'}).click();
    await panel.getByText('偏好已在其他窗口更新').waitFor();
    assert.equal(pref.placement,'fb_ob');
    assert.deepEqual(f.errors,[]);console.log('PASS: programming defaults UI, SDK/index evidence, custom alias and save conflict');
  }finally{await f.close();}
}
test().catch(e=>{console.error(e);process.exitCode=1;});
