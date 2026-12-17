const {chromium}=require('playwright'),fs=require('fs'),path=require('path'),root=path.resolve('../../..'),web=path.join(root,'website');
for (const d of ['public','qa','src']) fs.mkdirSync(d,{recursive:true});
const copy=(src,dest)=>fs.copyFileSync(path.join(root,src),'public/'+dest);
copy('src/PasswordTool.WinUI/Assets/Square150x150Logo.scale-200.png','logo.png');
for(const name of ['BeVietnamPro-Regular.ttf','BeVietnamPro-Bold.ttf','OFL.txt','homepage/hero-desktop-vault.png','homepage/feature-account-editor.png','homepage/extension-matching-login.png'])copy('website/assets/'+name,path.basename(name));
copy('.tmp/autofill-layout-20261015-a/ui-results/password-collapsed.png','approval-source.png');
(async()=>{const b=await chromium.launch({channel:'chrome'});try{
const page=await b.newPage({viewport:{width:1280,height:950},deviceScaleFactor:2});
const layout={vault:{width:1304,height:842,bar:34,skip:66,rows:[79,400,1201,44],lock:[1127,138,136,44],search:[79,228,310,32]},approval:[421,120,438,473],popup:[0,0,720,634]};
await page.route('**/*',r=>{const file=path.basename(new URL(r.request().url()).pathname);if(!/^(demo-login(-en)?\.html|demo-login\.js|navigation\.js|styles\.css|BeVietnamPro-(Bold|Regular)\.ttf|app-logo\.png)$/.test(file))return r.abort();return r.fulfill({path:path.join(web,/ttf|png/.test(file)?'assets':'',file)})});
for (const l of ['vi','en']){
await page.goto('https://demo.example.test/demo-login'+(l==='en'?'-en':'')+'.html');
await page.evaluate(async()=>{await document.fonts.ready;document.querySelector('.demo-guide').hidden=true;});
const box=page.locator('.demo-panel'),btn=page.locator('#demo-form button[type=submit]');
layout[l]={panel:await box.boundingBox(),button:await btn.boundingBox()};
// Retain the actual header, demo intro and form in one viewport, including after submit.
const shot=async n=>{
 const opts={animations:'disabled',caret:'hide'};
 await box.screenshot({...opts,path:'public/'+l+n+'.png'});
 await page.screenshot({...opts,path:'public/'+l+'-page-'+n+'.png',clip:{x:0,y:0,width:1280,height:644}});
};
await shot('empty');
await page.locator('#demo-username').fill('demo@example.test');
await page.locator('#demo-password').fill('sample-only-1234');await page.locator('#login-title').click();
await shot('full');await btn.click();await page.locator('#success-title').waitFor();
await page.evaluate(()=>document.activeElement.blur());await shot('done');
}
console.log(layout);fs.writeFileSync('src/layout.json',JSON.stringify(layout,null,2));
}finally{await b.close()}})()
