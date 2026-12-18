const {chromium}=require('playwright'),{pathToFileURL}=require('url'),path=require('path');
(async()=>{const b=await chromium.launch({channel:'chrome'});try{
const page=await b.newPage();await page.goto(pathToFileURL(path.resolve('../direction.html')).href);
for(let lang of ['VI','EN'])for(let suffix of ['','-SFX']){
const file='YourSafe-'+lang+suffix+'.mp4';
await page.setContent('<input type="file">');await page.locator('input').setInputFiles(path.resolve('..','V6',file));
const report=await page.evaluate(async(file)=>{
const v=document.createElement('video');v.src=URL.createObjectURL(document.querySelector('input').files[0]);document.body.replaceChildren(v);v.muted=true;
const once=event=>new Promise((res,rej)=>{v.addEventListener(event,res,{once:true});v.onerror=()=>rej(v.error.message)});
await v.play();await once('timeupdate');v.pause();
const canvas=document.createElement('canvas');canvas.width=192;canvas.height=108;
const ctx=canvas.getContext('2d',{willReadFrequently:true});let sample=[];
for(const f of [2,13,22,31,39,46,52,58,63,67,71,74,96,230,320,432,491,635,694,744,760,779,780,814,874,950,989]){
const seek=once('seeked');v.currentTime=(f+.2)/30;await seek;
ctx.drawImage(v,0,0,192,108);const data=ctx.getImageData(0,0,192,108).data;
let light=0,blue=0;for(let i=0;i<data.length;i+=4){if(data[i]>190)light++;if(data[i+2]-data[i]>85)blue++}sample.push([f,light,blue]);if(light+blue<10)throw Error('Invalid frame '+f);
}return [v.videoWidth,v.videoHeight,v.duration,sample]},file);
console.log(file,JSON.stringify(report))
}
}finally{await b.close()}})()
