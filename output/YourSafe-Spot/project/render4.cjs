const {bundle}=require('@remotion/bundler'),{openBrowser,selectComposition,renderMedia,renderStill}=require('@remotion/renderer'),path=require('path'),fs=require('fs');
const browserExecutable='C:/Program Files/Google/Chrome/Application/chrome.exe', chromeMode='chrome-for-testing';
(async()=>{
const lock=process.argv[2]==='lock',batch=lock||process.argv[2]==='render',serveUrl=path.resolve('build');
await bundle({entryPoint:path.resolve('src/v4.tsx'),outDir:serveUrl,publicDir:path.resolve('public')});
const puppeteerInstance=await openBrowser('chrome',{browserExecutable,chromeMode});
try{for(const lang of (process.argv[3]||'vi,en').split(',')){
const shared={serveUrl,browserExecutable,chromeMode,puppeteerInstance,inputProps:{lang}};
const composition=await selectComposition({...shared,id:'YourSafe'});
if(batch){
for(const [start,end] of (process.argv[4]==='head'?[[0,149]]:[[0,149],[874,1049]])){let next=0;await renderMedia({...shared,composition,frameRange:[start,end],outputLocation:path.resolve('qa/'+lang+'-v4-'+start+'.mp4'),codec:'h264',crf:15,x264Preset:'veryfast',imageFormat:'jpeg',jpegQuality:98,muted:true,concurrency:5,onProgress:p=>{if(p.renderedFrames>=next){console.log(lang,p.renderedFrames,p.encodedFrames);next+=100}}});}
}else{
const frames=process.argv[4]?process.argv[4].split(',').map(Number):lang==='vi'?[0,51,148,196,244,299,319,365,380,424,469,508,550,614,641,685,739,785,872]:[130,256,336,408,555,625,863];
for (let frame of frames)await renderStill({...shared,composition,frame,scale:.5,output:path.resolve('qa/v4'+lang+frame+'.png')});
console.log(lang,'previewed',frames);
}
}}finally{await puppeteerInstance.close({silent:true})}
})().catch(e=>{console.error(e);process.exitCode=1})
