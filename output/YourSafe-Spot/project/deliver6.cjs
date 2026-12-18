const {execFileSync}=require('child_process'),fs=require('fs');
const ff=(...a)=>execFileSync('ffmpeg',['-v','error',...a],{maxBuffer:32000000});
const hash=file=>ff('-i',file,'-map','0:v:0','-c','copy','-f','hash','-').toString().trim();
const frames=[2,13,23,31,39,46,94,133,230,364,432,491,635,694,744,757,774,780,814,845,868,894,919,946,989];
fs.mkdirSync('../V6',{recursive:true});
for(const lang of process.argv.slice(2)){
 const video='qa/'+lang+'-v6-709.mp4';
 const color='scale=in_range=full:out_range=tv:in_color_matrix=bt601:out_color_matrix=bt709,format=yuv420p';
 const filters=['-i','qa/'+lang+'-v5-0.mp4','-i','qa/'+lang+'-v6-751.mp4','-filter_complex','[0:v]trim=start_frame=150:end_frame=751,setpts=PTS-STARTPTS[mid];[1:v]setpts=PTS-STARTPTS[head];[2:v]setpts=PTS-STARTPTS[tail];[head][mid][tail]concat=n=3:v=1:a=0,setpts=N/30/TB,'+color];
 ff('-y','-i','qa/'+lang+'-v3.mp4',...filters,'-r','30','-c:v','libx264','-crf','15','-preset','fast','-threads','6','-color_range','tv','-colorspace','bt709','-color_trc','bt709','-color_primaries','bt709','-an',video);
 const vhash=hash(video);
 for(const bgm of [true,false]){
 const name='../V6/YourSafe-'+lang.toUpperCase()+(bgm?'':'-SFX')+'.mp4';
 ff('-y','-i',video,'-i','qa/v6'+(bgm?'mix':'sfx')+'.m4a','-map','0:v:0','-map','1:a:0','-c','copy','-metadata','title=YourSafe | '+(lang==='vi'?'Mật khẩu của bạn. Quyền kiểm soát của bạn.':'Your passwords. Your control.'),'-movflags','+faststart',name);
 const stat=JSON.parse(execFileSync('ffprobe',['-v','error','-show_entries','stream=codec_name,width,height,r_frame_rate,pix_fmt,nb_frames,duration,sample_rate,channels:format=duration,size','-of','json',name]));
 const [v,a]=stat.streams;
 if(vhash!==hash(name)||v.nb_frames!=990||v.width!==1920||v.height!==1080||v.r_frame_rate!=='30/1'||a.codec_name!=='aac'||Math.abs(a.duration-33)>.025||v.pix_fmt!=='yuv420p')throw Error(JSON.stringify(stat));
 console.log(name,JSON.stringify(stat));
 fs.writeFileSync('qa/'+lang+(bgm?'':'-sfx')+'-v6-probe.json',JSON.stringify({...stat,vhash},null,2));
 ff('-xerror','-i',name,'-f','null','-');
 if(bgm)ff('-y','-i',name,'-vf','select='+frames.map(n=>'eq(n\\,'+n+')').join('+')+',scale=480:270,tile=3x8','-frames:v','1','qa/'+lang+'-final-v6.jpg');
 if(!bgm){
 const raw=ff('-i',name,'-f','f32le','-ac','1','-ar','48000','-'),buf=new Float32Array(raw.buffer,raw.byteOffset,raw.length/4);
 const offsets=require('./qa/v6cues.json').filter(c=>[678248,371190,516263,421584].includes(c.id)).map(({frame})=>{
 const start=frame*1600;let max=0,peak=0;
 for(let i=start-1280;i<start+1280;i+=48){let e=0;for(let j=-144;j<144;j++)e+=buf[i+j]**2;if(e>max){max=e;peak=i}}
 return {frame,offsetMs:(peak-start)/48,amplitude:Math.sqrt(max/288).toFixed(4)}});
 console.log('sync',offsets.map(a=>a.offsetMs));fs.writeFileSync('qa/'+lang+'-v6-sync.json',JSON.stringify(offsets,null,2));
 }
 }
}

