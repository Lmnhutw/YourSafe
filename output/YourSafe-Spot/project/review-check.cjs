const {chromium}=require('playwright'),url=require('url'),path=require('path'),assert=require('node:assert/strict');
(async()=>{
 const b=await chromium.launch({channel:'chrome'});
 try{
  const page=await b.newPage({viewport:{width:1350,height:810}});
  page.setDefaultTimeout(7500);
  const errors=[];
  page.on('pageerror',error=>errors.push(error.message));
  await page.goto(url.pathToFileURL(path.resolve('../review.html')).href);
  const ready=async(t,lang)=>page.waitForFunction(({t,lang})=>Array.from(document.querySelectorAll('video')).every(v=>v.src.endsWith('-'+lang+'.mp4')&&v.readyState>=2&&!v.seeking&&Math.abs(v.currentTime-t)<.05),{t,lang});
  await ready(319/30,'VI');
  for(const lang of ['VI','EN']){
   if(lang==='EN'){await page.selectOption('#language',lang);await ready(260/30,'EN')}
   for(const n of [209,319,369,640,260]){
    await page.click('[data-frame="'+n+'"]');
    await ready(n/30,lang);
   }
   await page.locator('#slider').evaluate(el=>{el.value=14.31;el.dispatchEvent(new Event('input'))});
   await ready(14.31,lang);
   await page.click('#play');
   await page.waitForFunction(()=>{const v=document.getElementById('current');return !v.paused&&v.currentTime>5.55&&v.currentTime<7});
   await page.click('#play');
   const stats=await page.evaluate(()=>[...document.querySelectorAll('video')].map(v=>[v.currentTime,v.paused,v.duration,v.videoWidth]));
   assert(Math.abs(stats[0][0]-stats[1][0])<.13&&stats.every(s=>s[1]&&s[2]===30&&s[3]===1920));
   console.log(lang,stats);
   await page.click('[data-frame="260"]');await ready(260/30,lang);
  }
  assert.deepEqual(errors,[]);
  assert.equal(await page.innerText('#error'),'');
 }finally{await b.close()}
})().catch(err=>{console.error(err);process.exitCode=1})
