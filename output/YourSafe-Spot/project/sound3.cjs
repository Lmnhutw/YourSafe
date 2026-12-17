const {execFileSync:run}=require('child_process'),fs=require('fs');
const {shots}=require('./src/v3.json'),rate=48000,N=35*rate,pi=2*Math.PI;
const mix=new Float32Array(N*2),fx=new Float32Array(N*2);
let seed=2403;const noise=()=>((seed=Math.imul(1664525,seed)+1013904223>>>0)/2147483648)-1;
function write(buf,start,dur,pan,fn){
 const L=Math.sqrt(1-pan),R=Math.sqrt(1+pan),s=Math.round(start*rate);
 for(let i=0;i<dur*rate&&i+s<N;i++){const v=fn(i/rate,i);if(i+s<0)continue;buf[2*(s+i)]+=v*L;buf[2*(s+i)+1]+=v*R}
}
const hz=n=>440*Math.pow(2,(n-69)/12);
function pluck(b,t,n,g,p=0,d=.6){
 const w=pi*hz(n);
 write(b,t,d*2,p,x=>g*Math.min(1,x/.006)*Math.exp(-3.5*x/d)*(Math.sin(w*x+.72*Math.exp(-x*15)*Math.sin(2*w*x))+.14*Math.sin(w*2.005*x)+.08*Math.sin(w*3*x)));
}
const chords=[[38,54,57,61,64],[33,52,56,59,61],[40,52,56,59,66],[35,54,57,61,62],[38,54,57,61,64],[33,52,56,59,61],[40,52,56,59,66],[42,52,57,61,64],[38,54,57,61,64],[40,56,59,62,66],[42,52,57,61,64],[38,54,57,61,64],[35,54,57,61,62],[40,52,56,59,66],[33,52,56,59,61]];
for(let j=0;j<17;j++){
 const [bass,...keys]=chords[j<12?j:j===16?14:j-3],t=1.1+j*2,energy=j>=7&&j<10?1.1:j===0||j>11?.66:.84;
 keys.forEach((k,i)=>{
 const w=pi*hz(k);
 write(mix,t,2.85,(i-1.5)*.36,x=>.025*energy*Math.min(1,x/.29)*Math.min(1,(2.85-x)/.9)*(Math.sin(w*x)+.48*Math.sin(w*1.003*x)));
 pluck(mix,t+.013*i,k,.049*energy,(i-1.5)*.25,1.45);
 });
 for(const a of (j>=13?[0]:[0,.75,1.5])){
 const w=pi*hz(bass);
 write(mix,t+a,.78,0,x=>.135*energy*Math.min(1,x/.025)*Math.exp(-x*4.8)*(Math.sin(w*x)+.15*Math.sin(w*2*x)));
 }
 const pattern=j%2===0?[[0,2],[.375,3],[.75,1],[1.25,0],[1.5,2]]:[[.25,2],[.75,1],[1,0],[1.75,1]];
 for(const [a,i] of pattern){
 if(t+a>29.5||j===0&&a<.7)continue;
 const k=keys[i]+12;
 pluck(mix,t+a,k,.044*energy,i%2?-.35:.35,.53);pluck(mix,t+a+.375,k,.012,-.5,.68);
 }
 for(let i=0;i<8;i++){
 const a=t+i*.25;if(a<1||a>=29.5)continue;
 if(i===0||i===4||i===3&&j%2||i===6&&j>=7&&j<=9)write(mix,a,.35,0,x=>.23*energy*Math.sin(pi*(51*x+2.9*(1-Math.exp(-x*34))))*Math.exp(-x*13)*Math.min(1,x*600));
 if(i%4===2){let prev=0;write(mix,a,.23,.05,x=>{let v=noise(),l=prev;prev=v;return energy*(.055*(v-l)*Math.exp(-x*29)+.046*Math.sin(pi*194*x)*Math.exp(-x*26))})}
 if(i%2){let prev=0;write(mix,a,.09,i%4===1?.28:-.28,x=>{let v=noise(),l=prev;prev=v;return .028*energy*(v-l)*Math.exp(-x*58)})}
 }
}
[69,76,80,83].forEach((k,i)=>pluck(mix,31.6+i*.105,k,.066,i*.2-.3,1.9));
const dir='public/audio/sfx/',meta=require('./'+dir+'audio-manifest.json').assets;
const audio={},log=[];
function hit(scene,f,id,level,speed=1,pan=0){
 const m=meta.find(m=>m.id==='fs:'+id),start=(shots[scene].from+f)/30;
 if(!audio[id]){const tmp=run('ffmpeg',['-v','error','-i',dir+m.file,'-ar','48000','-ac','1','-f','f32le','-']);audio[id]=new Float32Array(tmp.buffer,tmp.byteOffset,tmp.length/4)}
 const a=audio[id],peak=a.reduce((p,x)=>Math.max(p,Math.abs(x)),.0001);
 const dur=a.length/rate/speed,lead=m.analysis.energy_peak_seconds/speed;
 write(fx,start-lead,dur,pan,(x,i)=>a[Math.min(a.length-1,Math.floor(i*speed))]*Math.min(1,x/.002,(dur-x)/.01)*level/peak);
 log.push({scene:shots[scene].name,frame:shots[scene].from+f,id,level,speed,peakOffset:lead})
}
hit(0,2,582896,.25,1.5);hit(0,10,789840,.25,1.85);hit(0,20,582896,.27,1.8);
for(let i=0;i<rate*2*1.1;i++){if(i>rate*2*.84)fx[i]*=Math.max(0,(.9-i/(rate*2))/.06)}
hit(0,39,789840,.21,1.1);hit(0,62,582896,.14,1.15);
hit(0,145,789840,.18,.76);hit(1,23,789840,.13,1.15);
[54,61,66,69].forEach((n,i)=>pluck(fx,(150+42)/30+.022*i,n,.085,-.2+i*.13,1.5));
hit(2,0,789840,.14);for(let i=0;i<8;i++)hit(2,Math.ceil((10+3*i)/.61),i%2?421584:516263,.31-.012*i,[1.14,1.38,1.25,1.47,1.3,1.41,1.21,1.35][i],-.1);
hit(2,76,582896,.13,1.23);hit(2,95,678248,.41,.95);hit(2,116,789840,.16,1.15);
hit(3,42,678248,.4,1.09);hit(3,101,678248,.39,.98);hit(3,110,582896,.12,1.1);
hit(4,8,582896,.12,.8);
shots[4].clicks.forEach((f,i)=>{hit(4,f,678248,[.41,.37,.39,.36][i],[1.05,1,.94,1.09][i],i===3?-.18:.15);if(i)hit(4,f-11,789840,.06,1.45)});
[76,81].forEach((n,i)=>pluck(fx,(540+209)/30+.085*i,n,.083,.1,1));
hit(5,34,678248,.32);hit(5,57,789840,.17,.67);hit(5,83,371190,.46,.91);
[76,81,85].forEach((n,i)=>pluck(fx,(840+96)/30+.055*i,n,.055,.1,1.2));
fs.writeFileSync('qa/v3cues.json',JSON.stringify(log,null,2));
for(const bgm of [true,false]){
 const data=new Float32Array(N*2);let peak=0;
 for(let i=0;i<data.length;i++){const t=i/(2*rate),x=fx[i]*1.23+(bgm?mix[i]*1.18:0);if(!Number.isFinite(x))throw Error('Invalid sample at '+t);data[i]=.91*Math.tanh(1.73*x)*Math.min(1,t/.07,(35-t)/1.22);peak=Math.max(peak,Math.abs(data[i]))}
 const base=bgm?'mix':'sfx';console.log(base,20*Math.log10(peak));
 run('ffmpeg',['-v','error','-y','-ar','48000','-ac','2','-f','f32le','-i','pipe:0','-c:a','aac','-b:a','256k','qa/v3'+base+'.m4a'],{input:Buffer.from(data.buffer)});
}
