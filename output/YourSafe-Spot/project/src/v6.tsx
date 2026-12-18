import React from 'react';
import {AbsoluteFill, Composition, Easing, Img, staticFile, registerRoot, useCurrentFrame, spring,delayRender,continueRender,cancelRender} from 'remotion';
import layout from './layout.json';
import {shots} from './v6.json';
const W=1920,H=1080,blue='#204bdb',ink='#182321',paper='#f5f6f2',bg='radial-gradient(ellipse at 50% 43%,#102961 0%,#09142e 45%,#070d1b 87%)',shadow='0 44px 95px -28px #193e7f36,0 8px 24px #142e580d,0 0 0 1px #273d5a22';
const A=(left=0,top=0,width?,height?,extra={})=>({position:'absolute' as const,left,top,width,height,...extra});
const mix=(a,b,t)=>a+(b-a)*t,clamp=x=>Math.max(0,Math.min(1,x)),B=Easing.bezier,
out=B(.22,1,.36,1),swift=B(.4,0,.2,1),smooth=B(.65,0,.35,1),hop=B(.55,0,.18,1),snappy=B(.16,1,.3,1),exit=B(.7,0,.84,0);
const r=(f,a,d,e=x=>x)=>e(clamp((f-a)/d)),sp=(f,d=14,k=180)=>spring({fps:30,frame:f,config:{damping:d,stiffness:k}});
const cam=(x,y,s)=>({transformOrigin:'0 0',transform:'translate('+(960-x*s)+'px,'+(540-y*s)+'px) scale('+s+')'});
const photo=(file,width,left=0,top=0)=> <Img src={staticFile(file+'.png')} style={A(left,top,width)}/>;
const crop=(file,x,y,w,h,left=x,top=y,style={})=><div style={A(left,top,w,h,{overflow:'hidden',...style})}>{photo(file,file==='approval-source'?1280:1304,-x,-y)}</div>;
const V='hero-desktop-vault',vc=(...args)=>crop(V,...args);
const logo=(end=false)=><div style={A(0,end?326:44,W,end?218:82,{display:'flex',gap:end?35:19,alignItems:'center',justifyContent:'center',fontSize:end?162:56,letterSpacing:'-.048em',color:end?'white':ink})}><Img src={staticFile('logo.png')} width={end?218:82}/><span>Your<span style={{color:end?'#4271ff':blue}}>Safe.</span></span></div>;
const title=(a,b,y=147,size=91,o=1)=><div style={A(0,y,W,undefined,{lineHeight:1.16,letterSpacing:'-.05em',fontSize:size,textAlign:'center',opacity:o,transform:'translateY('+((1-o)*18)+'px)'})}>{a} <span style={{color:blue}}>{b}</span></div>;
const pointer=(x,y,dt,opacity=1,double=false)=>{
const press=dt<1?r(dt,-2,3,swift):1-r(dt,1,6,B(.34,1.45,.64,1));
return <div style={A(x,y,0,0,{opacity,zIndex:15})}>{(double?[0,3]:[0]).map((delay,i)=>{const t=r(dt,delay,double?10:18),rad=double?mix(14,i?78:54,out(t)):40*(.3+1.2*out(t));return t>0&&t<1&&<div key={i} style={A(-rad,-rad,rad*2,rad*2,{border:'4px solid '+blue,borderRadius:'50%',background:'#204bdb1c',opacity:1-t})}/>})}
<svg width="45" height="54" viewBox="0 0 55 65" style={A(-4,-4,45,54,{transformOrigin:'4px 4px',transform:'scale('+(1-.16*press)+')',filter:'drop-shadow(0 4px 4px #0004)'})}><path d="M5 4L49 39 29 41 40 59 31 63 20 45 6 58Z" fill="#162233" stroke="white" strokeWidth="4" strokeLinejoin="round"/></svg></div>};
const pressFlash=(p,color=paper)=><AbsoluteFill style={{background:color,opacity:p,pointerEvents:'none',zIndex:30}}/>;
const dx=177.6,dy=299,z=1.2;
const eye=f=>{const e=r(f,24,102,B(.2,0,.25,1)),s=mix(2.75*(1+.015*r(f,0,24,smooth)),1,e),x=mix(dx+z*449,960,e),y=mix(dy+z*452,540,e);return {x,y,s,top:y-540/s}};
const rows=Array.from({length:8},(_,i)=>i);
const cues=rows.map(i=>{let k=24;while(k<126&&eye(k).top>dy+z*(334+i*44))k++;return k===24?-99:k});
function Vault({f,mode='open',vi=true}){
const filter=mode==='find',end=mode==='end',open=false,t=f-34,fade=(i,x,y)=>{if(!end)return {};let p=r(t,4+4*i,14,Easing.in(Easing.quad));return {opacity:1-p,transform:'translate('+x*p+'px,'+y*p+'px)',filter:p>0&&p<1?'blur('+7*p+'px)':'none'}};
const count=filter?Math.min(8,Math.max(0,Math.floor((f-10)/3)+1)):(end||mode==="saved")?8:0;
const q='YourSafe'.slice(0,count);
const up=filter?r(f,40,7,B(.35,0,.2,1)):(!filter?1:0),focus=filter?r(f,4,4)*(1-r(f,58,6)):0;
return <div style={A(0,0,1304,776)}>
<div style={A(0,0,1304,776,{background:'#f7f9fb',boxShadow:shadow,borderRadius:18,...fade(4,0,40)})}/>
<div style={A(0,0,1304,776,{borderRadius:18,overflow:'hidden'})}>
{vc(0,34,55,742,0,34,fade(0,-140,0))}
{vc(55,100,916,114,55,34,fade(1,-90,-20))}
<div style={A(971,34,333,114,end&&t>=0?{opacity:0}:{})}>{vc(971,100,333,114,0,0)}
{end&&<div style={A(154,36,141,49,{background:'white'})}/>}</div>
{vc(0,0,1304,34,0,0,fade(3,0,-60))}
<div style={A(55,148,1249,152,fade(2,0,-50))}>{vc(55,214,1249,152,0,0)}
{true&&<div style={A(24,14,310,32,{borderRadius:5,border:'1px solid #bdc7d2',borderBottom:focus?'2px solid '+blue:'1px solid #bdc7d2',background:'white',paddingLeft:10,lineHeight:'30px',font:'14px/30px Segoe UI',color:'#18191a'})}>{q}{filter&&f>=8&&f<67&&(f<34||Math.floor((f-34)/8)%2===0)&&<span style={{borderRight:'1px solid '+blue}}/>}</div>}
{q&&<div style={A(342,15,93,30,{background:'#fff',border:'1px solid #ddd',color:ink,borderRadius:4,textAlign:'center',font:'13px/28px Segoe UI'})}>Clear filters</div>}</div>
<div style={A(79,300,1201,452,{background:'white',borderRadius:7,border:'1px solid #e4e6ea',...fade(4,0,40)})}/>
{vc(79,366,1201,34,79,300,fade(3,60,-40))}
{filter&&f>=41&&f<57&&<div style={A(79,334,1201,44,{border:'1px dashed #a4b9e1',opacity:1-r(f,55,2)})}/>}
{rows.map(i=>{let target=i===2;if(!filter&&!target)return null;
const away=filter&&!target?r(f,42+(i>2?i-1:i)*.4,5):0,lit=open&&!target?.38+.62*r(f,24,26,out):1;
const h=open?r(f,cues[i],3)*(1-r(f,cues[i]+6,18,out)):0;
// The real result lifts out of row three and seats in row one. Its
// original footprint stays empty until the moving row has landed.
const seated=filter&&target;
const air=seated?up*(1-r(f,43,12,B(.5,0,.8,.75))):0;
const seam=seated&&f>=55?1-r(f,57,8):0;
const scale=1+.052*air-(seated&&f>=55?.005*(1-r(f,55,4,Easing.out(Easing.quad))):0);
const y=334+44*i-88*(target?up:0)+8*away;
return <div key={i} style={A(79,y,1201,44,{zIndex:target?2:1,opacity:(1-away)*lit,
  transform:seated?'perspective(900px) translateY('+(-42*air)+'px) rotateX('+(16*air)+'deg) scale('+scale+')':'none',
  boxShadow:air>0?'0 '+(18*air)+'px '+(27*air)+'px #14237838':'none',...(end?fade(2.75,80,30):{})})}>
{seam>0&&<div style={A(0,41,1201,3,{zIndex:4,background:'linear-gradient(90deg, transparent,#204bdb 7%,#204bdb 93%,transparent)',transform:'scaleX('+r(f,55,5,Easing.out(Easing.cubic))+')',opacity:seam,boxShadow:'0 -2px 7px #204bdb55'})}/>} 
{vc(79,400+44*i,1201,44,0,0)}{target&&<div style={A(100,2,380,40,{background:'white',color:'#171717',font:'14px/40px Segoe UI'})}><span style={{marginLeft:9}}>YourSafe Demo</span><span style={A(209,0)}>demo@example.test</span><div style={A(189,8,1,23,{background:'#ddd'})}/></div>}
{target&&(open||up>0)&&<AbsoluteFill style={{background:open?'rgba(32,75,219,'+(.075+.12*(1-r(f,24,31)))+')':'#204bdb14',borderLeft:'4px solid '+blue,outline:filter&&f>=58?'2px solid '+blue:'none'}}/>}
{h>0&&<AbsoluteFill style={{opacity:h,border:'1px solid '+blue,background:'linear-gradient(100deg,#204bdb08 '+(r(f,cues[i],18)*135-35)+'%,#204bdb40 '+(r(f,cues[i],18)*135-16)+'%,#204bdb05 '+(r(f,cues[i],18)*135)+'%)'}}/>}</div>})}
</div>
</div>}

function Editor({f}){
 const n=12+Math.floor(8*r(f,42,9)),face='14px/28px Segoe UI';
 return <div style={A(0,0,1304,842,{borderRadius:14,overflow:'hidden',boxShadow:shadow})}>
 {photo('feature-account-editor',1304)}
 {[[216,225,486,'YourSafe Demo'],[216,293,480,'demo@example.test'],[797,241,343,'https://lmnhutw.github.io/YourSafe/demo-login'],[797,273,355,'Autofill matches https://lmnhutw.github.io.']].map(([x,y,w,t],i)=><div key={i} style={A(x,y,w,i===3?21:26,{font:i===3?'12px/20px Segoe UI':face,background:'white',paddingLeft:4,color:'#222'})}>{t}</div>)}
 <div style={A(212,362,364,28,{background:'white',font:'14px/28px Segoe UI',paddingLeft:8,letterSpacing:1,color:'#181818'})}>{'●'.repeat(n)}</div>
 <div style={A(209,360,370,32,{borderRadius:4,boxShadow:'0 0 0 2px '+blue,opacity:r(f,41,5)*(1-r(f,70,12))})}/>
 </div>
}
function Opening({f,vi}){
 // One continuous filmstrip, accelerating into the lead word.
 if(f<80){
 if(f>=76)return <AbsoluteFill style={{background:'black'}}/>;
 const cuts=[0,11,21,30,38,45,51,57,62,66,70,73,76];
 const shots=[[0,652,388,1.33],[3,707,399,1.48],[1,504,315,2.04],[2,692,377,3.02],[5,360,433,2.29],[4,610,329,1.72],[0,500,310,1.88],[3,500,268,2.08],[1,478,374,2.21],[2,692,377,3.06],[3,706,404,1.48],[0,652,388,1.35]];
 const j=cuts.findIndex(n=>n>f)-1,d=cuts[j+1]-cuts[j],u=f-cuts[j],p=u/d;
 const scroll=.09*p+.91*r(u,d-Math.min(4,d-1),Math.min(4,d-1),smooth);
 return <AbsoluteFill style={{background:'#e0e7f4',overflow:'hidden'}}>
 {[j,j+1].map(k=>{
 if(k===shots.length)return <div key={k} style={A(W*(1-scroll+.045),0,W,H,{background:bg})}/>;
 const [i,x,y,z]=shots[k],offset=k-j-scroll+.045;
 return <div key={k} style={A(W*offset,0,W-6,H,{overflow:'hidden',background:paper})}>
 <div style={A(0,0,1384,960,cam(x,y,z*(1+.018*clamp(p-(k-j)))))}>
 {i===0&&<Vault f={0} mode="find"/>}
 {i===1&&<Editor f={k===8?65:0}/>}
 {i===2&&<div style={A(0,0,1384,960)}>{photo('04-password-generator',1384)}
 <div style={A(440,536,495,29,{background:'white',font:'15px/29px Segoe UI'})}>••••••••••••••••••••</div></div>}
 {i===3&&photo('audit-results-demo',1384)}
 {i===4&&photo('06-encrypted-backup',1384)}
 {i===5&&photo('demo-code',720)}

 </div></div>})}</AbsoluteFill>}
 const t=(f-80)*1.34,a=r(t,18,24,hop),s=mix(2.3*(1+.06*r(t,6,12)),1,r(t,18,12,hop)),crash=r(t,82,12,Easing.in(Easing.cubic));
 const w=vi?['Mật khẩu','của','bạn.']:['Your','passwords.'];
 return <AbsoluteFill style={{background:bg}}>
 <AbsoluteFill style={{transform:'scale('+(1+.22*crash)+')',opacity:1-crash,filter:crash?'blur('+9*crash+'px)':'none'}}>
 <div style={A(0,427-38*r(t,34,17,swift),W,180,{display:'flex',alignItems:'center',justifyContent:'center',fontSize:132,letterSpacing:'-.055em',gap:33,color:'white'})}>
 {w.map((word,i)=><span key={i} style={{whiteSpace:'nowrap',transformOrigin:'50% 64%',opacity:i?r(t,24+(i-1)*5,6):r(t,0,6),transform:i?'translateX('+((1-a)*(vi?290:364)+66*(1-r(t,24+(i-1)*5,12,out)))+'px)':'translateX('+(vi?286:351)*(1-a)+'px) scale('+s+')'}}>{word}</span>)}</div>
 <div style={A(0,580+30*(1-r(t,35,15,out)),W,150,{opacity:r(t,35,15),fontSize:vi?89:110,letterSpacing:'-.05em',color:'#4e7eff',textAlign:'center'})}>{vi?'Quyền kiểm soát của bạn.':'Your control.'}</div>
 </AbsoluteFill></AbsoluteFill>
}
// The popup, page, and toolbar share browser coordinates. Only the desktop
// window owns the permission prompt. Pointer targets live in their owner.
const view = (left, top, scale) => ({left, top, scale});
const blendView = (a, b, t) => view(mix(a.left,b.left,t), mix(a.top,b.top,t), mix(a.scale,b.scale,t));
const screenPoint = (v, x, y) => [v.left + v.scale*x, v.top + v.scale*y];
const place = (v, w, h, extra={}) => A(v.left,v.top,w,h,{
  transformOrigin:'0 0',transform:'scale('+v.scale+')',...extra,
});
const tabH=94, pinX=1160, pinY=69, popupWidth=472, popupX=1280-popupWidth-18, popupY=tabH+4;
const windowShadow='0 32px 80px -24px #10245144,0 5px 18px -4px #1c34511c,0 0 0 1px #a9b9d3';
const Glyph = ({d, size=21}) => <svg width={size} height={size} viewBox="0 0 24 24" fill="none"
  stroke="currentColor" strokeWidth={1.8} strokeLinecap="round" strokeLinejoin="round"><path d={d}/></svg>;

function Browser({f,vi,box,opacity}){
  const l=vi?'vi':'en';
  const [show,fill,approve,submit]=shots[4].clicks;
  const pop=r(f,show+1,8,out)*(1-r(f,fill+5,7,swift));
  const lit=r(f,show-17,12,out)*(1-r(f,fill+7,9));
  const filled=r(f,approve+15,6), success=r(f,submit+2,8,swift);
  const path=vi?'demo-login':'demo-login-en';
  return <div style={place(box,1280,tabH+644,{
    opacity,background:paper,overflow:'hidden',boxShadow:windowShadow,borderRadius:18,
    color:'#26374c',font:'16px "Segoe UI"',isolation:'isolate',
  })}>
    <div style={A(0,0,1280,tabH,{background:'#dce5f4'})}>
      <div style={A(12,7,300,39,{display:'flex',alignItems:'center',gap:13,background:'white',borderRadius:'13px 13px 0 0',padding:'0 15px'})}>
        <Img src={staticFile('logo.png')} width={23}/>
        <span style={{flexGrow:1}}>{vi?'Đăng nhập thử':'Demo login'} · YourSafe</span>
        <Glyph d="M6 6l12 12M18 6L6 18" size={15}/>
      </div>
      <div style={A(330,17)}><Glyph d="M5 12h14M12 5v14" size={18}/></div>
      <div style={A(1150,14,115,20,{display:'flex',justifyContent:'space-between'})}>
        {['M5 12h14','M5 5h14v14H5z','M5 5l14 14M19 5L5 19'].map(d=><Glyph key={d} d={d} size={16}/>)}
      </div>
      <div style={A(0,45,1280,49,{background:'#fff',display:'flex',alignItems:'center',gap:20,padding:'0 20px',borderBottom:'1px solid #ccd5df'})}>
        <Glyph d="M20 12H4m7-7-7 7 7 7"/><span style={{opacity:.45,display:'flex'}}><Glyph d="M4 12h16m-7-7 7 7-7 7"/></span>
        <Glyph d="M20 11a8 8 0 1 0-2 7M20 4v7h-7"/>
        <div style={{display:'flex',alignItems:'center',gap:14,padding:'0 17px',height:36,width:989,borderRadius:22,background:'#edf2f9',fontSize:17}}>
          <Glyph d="M3 7h4m5 0h9M7 7a2.5 2.5 0 1 0 5 0 2.5 2.5 0 1 0-5 0M3 17h10m5 0h3m-8 0a2.5 2.5 0 1 0 5 0 2.5 2.5 0 1 0-5 0" size={18}/>
          <span>lmnhutw.github.io<span style={{color:'#5c7086'}}>/YourSafe/{path}</span></span>
          <div style={{marginLeft:'auto',display:'flex'}}><Glyph d="M12 3l3 6 6 .9-4.5 4.5 1 6.5L12 18l-5.5 2.9 1-6.5L3 9.9 9 9z" size={18}/></div>
        </div>
      </div>
      <div style={A(pinX-20,pinY-20,40,40,{background:'rgba(32,75,219,'+(.065+.08*lit)+')',borderRadius:11,boxShadow:'0 0 0 '+(2*lit)+'px #7294f4'})}>
        {photo('logo',32,4,4)}
      </div>
      <div style={A(1197,59)}><Glyph d="M4 5h5a3 3 0 1 1 6 0h4v5a3 3 0 1 1 0 6v4h-5a3 3 0 1 0-6 0H4v-5a3 3 0 1 0 0-6z"/></div>
      <div style={A(1243,58,7,24,{display:'flex',flexDirection:'column',justifyContent:'space-around'})}>
        {[0,1,2].map(n=><span key={n} style={{width:4,height:4,borderRadius:4,background:'#334861'}}/>)}
      </div>
    </div>
    <div style={A(0,tabH,1280,644,{overflow:'hidden'})}>
      {photo(l+'-page-empty',1280)}
      <AbsoluteFill style={{opacity:filled}}>{photo(l+'-page-full',1280)}</AbsoluteFill>
      <AbsoluteFill style={{opacity:success}}>{photo(l+'-page-done',1280)}</AbsoluteFill>
    </div>
    {pop>0&&<div style={A(popupX,popupY,popupWidth,634*popupWidth/720,{
      opacity:pop,transformOrigin:(pinX-popupX)+'px 0',
      transform:'translateY('+(-8*(1-pop))+'px) scale('+(.93+.07*pop)+')',
      background:'#eff4fa',boxShadow:'0 16px 36px #152c5140,0 1px 6px #152c5122,0 0 0 1px #b6c9e2',borderRadius:20,
    })}>
      <div style={A(pinX-popupX-8,-8,16,16,{background:'#eff4fa',transform:'rotate(45deg)',border:'1px solid #b6c9e2'})}/>
      <AbsoluteFill style={{borderRadius:20,overflow:'hidden'}}>{photo('extension-matching-login',popupWidth)}</AbsoluteFill>
    </div>}
  </div>
}

// Keep the same vault and native title bar as the opening. The scrim and
// permission surface are clipped together to the bounds of this window.
const dialogZoom=1.29, dialogX=652-219*dialogZoom,dialogY=407-236.5*dialogZoom;
function DesktopRequest({f,box}){
  const [,,yes]=shots[4].clicks;
  const show=r(f,106,10,out)*(1-r(f,yes+4,6,swift));
  return <div style={place(box,1304,776,{borderRadius:18,overflow:'hidden',boxShadow:windowShadow,background:'white'})}>
    <div style={A(0,0,1304,776,{isolation:'isolate'})}><Vault f={150} mode="saved"/></div>
    <div style={A(0,0,200,33,{display:'flex',alignItems:'center',paddingLeft:14,gap:9,font:'600 18px Segoe UI',background:'white'})}><Img src={staticFile('logo.png')} width={27}/>YourSafe</div>
    <div style={A(0,34,1304,742,{background:'#0e192b',opacity:show*.46})}/>
    <div style={A(dialogX,dialogY,438,473,{
      boxShadow:'0 20px 65px #08192b50,0 2px 10px #08192b30',opacity:show,transformOrigin:'0 0',
      transform:'scale('+dialogZoom*(.965+.035*show)+')',borderRadius:8,overflow:'hidden',background:'white',font:'14px Segoe UI',color:'#1a1a1a'
    })}>
      {crop('approval-source',...layout.approval,0,0)}
      <div style={A(54,119,348,30,{background:'white',font:'600 16px/26px Segoe UI'})}>https://lmnhutw.github.io</div>
      <div style={A(54,181,345,43,{background:'white',font:'600 14px/21px Segoe UI'})}>YourSafe Demo<div style={{font:'14px/20px Segoe UI',color:'#535353'}}>demo@example.test</div></div>
    </div>
  </div>
}

function Tour({f,vi}){
  const [pin,fill,approve,submit]=shots[4].clicks;
  // The browser stays mounted and moves back, with its tab still visible
  // beside the vault, then returns to the precise same page after approval.
  const intro=r(f,0,18,swift), switchToApp=r(f,fill+5,20,hop);
  const backToWeb=r(f,approve+6,21,hop), pullBack=r(f,submit+7,21,smooth);
  const appFocus=switchToApp-backToWeb;
  const overApp=r(f,fill+7,7,swift)*(1-r(f,approve+6,8,swift));
  let browser=blendView(view(270,295,1),view(225,178,1.15),intro);
  browser=blendView(browser,view(96,163,1.35),r(f,pin-20,20,hop));
  browser=blendView(browser,view(-57,158,1.475),r(f,fill-20,20,hop));
  browser=blendView(browser,view(64,212,1.025),switchToApp);
  browser=blendView(browser,view(126,157,1.23),backToWeb);
  browser=blendView(browser,view(213,175,1.168),pullBack);
  const app=blendView(view(680,240,.84),view(392,173,1.1),appFocus);
  const btn=layout[vi?'vi':'en'].button;
  const targets=[
    screenPoint(browser,pinX,pinY),
    screenPoint(browser,popupX+594*popupWidth/720,popupY+355*popupWidth/720),
    screenPoint(app,dialogX+318*dialogZoom,dialogY+434*dialogZoom),
    screenPoint(browser,btn.x+btn.width*.72,tabH+btn.y+btn.height*.52),
  ];
  // At each switch release the old window before it moves. The arrow
  // remains in screen space while the next control comes into view.
  const start=[1005,576];
  const cursorFrom=[
    start,screenPoint(view(96,163,1.35),pinX,pinY),
    screenPoint(view(-57,158,1.475),popupX+594*popupWidth/720,popupY+355*popupWidth/720),
    screenPoint(view(392,173,1.1),dialogX+318*dialogZoom,dialogY+434*dialogZoom)
  ];
  const clicks=shots[4].clicks;
  let idx=0;while(idx<3&&f>=clicks[idx]+6)idx++;
  const [x0,y0]=cursorFrom[idx], [tx,ty]=targets[idx];
  const dt=f-clicks[idx], u=r(dt,idx===2?-30:-22,idx===2?23:16,swift);
  const vx=tx-x0,vy=ty-y0,len=Math.max(1,Math.hypot(vx,vy));
  const bow=Math.sin(u*Math.PI)*Math.min(84,len*.12);
  const cx=mix(x0,tx,u)-vy*bow/len,cy=mix(y0,ty,u)+vx*bow/len;
  const cue=idx>0&&f-clicks[idx-1]<18?f-clicks[idx-1]:dt;
  const copy=vi?
    [['Mở tiện ích','YourSafe.'],['Chọn tài khoản và bấm','Fill.'],['Xác nhận trong','ứng dụng YourSafe.'],['Trở lại trình duyệt và','đăng nhập.']]:
    [['Open the','YourSafe extension.'],['Choose a login and click','Fill.'],['Approve in the','YourSafe app.'],['Back in the browser,','sign in.']];
  const cuts=[0,pin+5,fill+9,approve+10,350];
  return <>
    {f<18&&<AbsoluteFill style={{opacity:1-r(f,6,12,swift)}}><Saved vi={vi} f={149}/></AbsoluteFill>}
    <Browser f={f} vi={vi} box={browser} opacity={r(f,2,8,swift)}/>
    {overApp>0&&<AbsoluteFill style={{opacity:overApp}}>
      <div style={place(browser,1280,tabH+644,{background:'#11284630',borderRadius:18})}/>
      <DesktopRequest f={f} box={app}/>
    </AbsoluteFill>}
    {copy.map(([p,q],i)=>{
      const o=r(f,i===0?9:cuts[i],i===0?9:6)*(1-r(f,cuts[i+1]-5,5));
      return o>0&&<React.Fragment key={i}>{title(p,q,40,74,o)}</React.Fragment>
    })}
    {pointer(cx,cy,cue,r(f,16,6)*(1-r(f,submit+6,9)))}
  </>
}
const symbols=[
'M4 10h16v12H4z M7 10V7a5 5 0 0 1 10 0v3 M12 15v3',
'M12 3a9 9 0 1 0 9 9 M12 7v5l4 2 M17 5l2 2 4-5',
'M14 13a6 6 0 1 0-3-3L2 19v3h5v-3h3v-2z M17 7h.1',
'M3 4h18v16H3z M3 9h18 M7 6.5h.1 M10 6.5h.1 M9 14h6 M12 11v6',
'M4 3h12l5 5v13H3V3z M7 3v6h9V3 M7 21v-8h10v8'];
function Hub({f:frame,vi}){const f=frame+29;
const turn=180,bloom=0,size=sp(f-52,14,170),grow=r(f,62,9,Easing.out(Easing.quad)),breath=1+.008*Math.sin((f-71)*.12)*grow;
const paths=[[330,348,756,512],[330,770,756,653],[960,872,960,718],[1590,770,1164,653],[1590,348,1164,512]];
const colors=['#62a0ff','#40ddc4','#71befd','#ad9bff','#6bdafa'];
const labels=vi?['Mật khẩu','Mã xác thực','Mã khôi phục','Tiện ích','Sao lưu']:['Passwords','Verification codes','Recovery codes','Extension','Backups'];
return <AbsoluteFill style={{background:bg,perspective:2500}}>
<div style={A(0,0,W,H,{opacity:r(f,15,28),background:'radial-gradient(#82b9ff35 1.4px,transparent 1.5px) 0 0/40px 40px',maskImage:'radial-gradient(ellipse,black,transparent 78%)'})}/>
<div style={A(0,85,W,110,{opacity:r(f,24,18),textAlign:'center',color:'white',fontSize:83,letterSpacing:'-.045em'})}>{vi?'Một kho trên máy bạn.':'One vault on your device.'}</div>
<svg style={A(0,0,W,H)} width={W} height={H}>
<defs><filter id="gl" x="-60%" y="-60%" width="220%" height="220%"><feGaussianBlur stdDeviation="10"/></filter></defs>
{paths.map(([a,b,c,d],i)=>{const color=colors[i],curved=i===2?'L960 718':'C'+mix(a,c,.61)+' '+b+' '+mix(a,c,.39)+' '+d+' '+c+' '+d;
const path='M'+a+' '+b+curved;
return <g key={i} fill="none" strokeLinecap="round" opacity={grow}>
{[21,7,2].map((w,k)=><path key={k} d={path} stroke={k===2?'white':color} pathLength={1} strokeDasharray={grow+' 2'} strokeWidth={w} opacity={[.55,.94,.5][k]} filter={k===0?'url(#gl)':undefined}/>)}
<path d={path} stroke="white" strokeWidth="5" opacity={r(f,71,8)} strokeDasharray="16 58" strokeDashoffset={-((f-62)*4.6+i*37)}/></g>})}</svg>
{paths.map(([a,b],i)=><div key={i} style={A(a-260,b-70,520,170,{textAlign:'center',color:'white',opacity:Math.min(1,size),transformOrigin:'50% 70px',transform:'scale('+size+')'})}>
<div style={{width:140,height:140,margin:'auto',background:'linear-gradient(140deg,#233c6b,#111f41)',borderRadius:38,display:'grid',placeItems:'center',border:'2px solid '+colors[i],boxShadow:'0 0 44px '+colors[i]+'38'}}><svg width="70" height="70" viewBox="0 0 24 24"><path d={symbols[i]} stroke={colors[i]} strokeWidth="1.65" fill="none" strokeLinejoin="round" strokeLinecap="round"/></svg></div>
<div style={{marginTop:16,fontSize:38,letterSpacing:'-.025em'}}>{labels[i]}</div></div>)}
{turn<90?<AbsoluteFill style={{background:paper,transform:'scale('+(1-.56*r(f,0,21,smooth))+') rotateY('+turn+'deg)',overflow:'hidden',borderRadius:38*r(f,0,14)}}><Tour f={269} vi={vi}/></AbsoluteFill>:
<div style={A(744,384,432,340,{opacity:r(frame,0,11),transform:'scale('+(breath*(.78+.22*sp(frame,17)))+') rotateY('+(turn-180)+'deg)',background:'linear-gradient(150deg,#fefeff,#e5edff)',borderRadius:55,boxShadow:'0 0 90px #3263cc77, inset 0 0 0 3px white',textAlign:'center',fontSize:62,letterSpacing:'-.05em',paddingTop:32})}><Img src={staticFile('logo.png')} style={{width:180,display:'block',margin:'0 auto 9px'}}/>Your<span style={{color:blue}}>Safe.</span></div>}
<div style={A(956,266,8,550,{opacity:bloom,background:'white',boxShadow:'0 0 65px 24px #7fafff',borderRadius:'50%'})}/></AbsoluteFill>}


function Find({f:frame,vi}){
 const f=frame*.61;
const b=B(.33,0,.15,1),wide=r(f,34,12,b),push=r(f,56,16,b);
const x=mix(mix(362,652,wide),198,push),y=mix(mix(245,388,wide),356,push),s=mix(mix(2.38,1.08,wide),2.4,push);
const u=r(f,46,11,B(.45,0,.2,1)),px=mix(407,108,u),py=mix(218,356,u)+60*Math.sin(Math.PI*u);

return <>
<div style={A(0,0,1304,776,{...cam(x,y,s),transform:'translateY(74px) '+cam(x,y,s).transform})}><Vault f={f} mode="find"/></div>
{pointer(960+(px-x)*s,614+(py-y)*s,f-58,r(f,42,5)*(1-r(f,62,5)),true)}
<div style={A(0,0,W,190,{background:'linear-gradient('+paper+' 82%,#f5f6f200)'})}/>
{title(vi?'Gõ tên.':'Find your account',vi?'Tìm đúng tài khoản.':'by name.',45,80)}
{pressFlash(r(frame,112,8))}</>}
function Saved({vi,f}){
return <AbsoluteFill style={{background:paper}}>
{title(vi?'Đã lưu':'Password',vi?'mật khẩu mới.':'saved.',42,78)}
<div style={place(view(256,182,1.08),1304,776)}><Vault f={150} mode="saved"/>
<div style={A(79,334,1200,44,{border:'2px solid '+blue,borderRadius:4,opacity:1-r(f,130,19)})}/></div>
</AbsoluteFill>}
function Edit({f,vi}){
 const zoom=r(f,10,26,hop)*(1-r(f,69,25,hop)),s=1+zoom*.83;
 const x=mix(652,548,zoom),y=mix(421,367,zoom);
 const u=r(f,12,24,swift),v=r(f,66,30,swift);
 const px=mix(mix(276,709,u),1127,v),py=mix(mix(244,376,u),815,v)-52*Math.sin(v*Math.PI);
 return <>
 <div style={A(0,0,1304,842,{...cam(x,y,s),transform:'translateY(71px) '+cam(x,y,s).transform})}><Editor f={f}/></div>
 <div style={A(0,0,W,188,{background:'linear-gradient('+paper+' 80%,transparent)'})}/>
 {title(vi?'Cập nhật':'Update',vi?'trong vài giây.':'in seconds.',40,80)}
 {pointer(960+(px-x)*s,611+(py-y)*s,f<64?f-42:f-101,r(f,6,6)*(1-r(f,106,8)))}
 {f>=107&&<AbsoluteFill style={{opacity:r(f,107,10,swift)}}><Saved f={f} vi={vi}/></AbsoluteFill>}
 {pressFlash(1-r(f,0,7))}</>}
function Eye({t}){
 const m=r(t,7,37,smooth), shape=r(t,12,36,swift), iris=r(t,29,21,out),settle=r(t,54,23,hop);
 const x=mix(mix(1606,960,m),960,m),y=mix(mix(190,540,m),317,settle);
 const glow=Math.sin(Math.PI*r(t,47,30));
 const scale=mix(1, .76,settle);
 const a=mix(81,184,shape),b=mix(26,110,shape),c=mix(24,0,shape),k=mix(80,99,shape);
 const path='M '+(-a)+' 0 C '+(-a)+' '+(-c)+' '+(-k)+' '+(-b)+' 0 '+(-b)+' C '+k+' '+(-b)+' '+a+' '+(-c)+' '+a+' 0 C '+a+' '+c+' '+k+' '+b+' 0 '+b+' C '+(-k)+' '+b+' '+(-a)+' '+c+' '+(-a)+' 0 Z';
 return <div style={A(x,y,0,0,{transform:'scale('+scale+')',zIndex:12})}>
 <svg style={A(-245,-245,490,490,{overflow:'visible',opacity:1-r(t,69,7)})} viewBox="-245 -245 490 490">
 <circle r={149*shape} fill="#fff"/>
 <path d={path} fill={'rgb('+mix(32,7,shape)+','+mix(75,55,shape)+','+mix(219,120,shape)+')'}/>
 <g opacity={shape}><path d="M-184 0 Q-89 -45 -76 -61 Q0 -126 76 -61 Q89 -45 184 0 Q89 45 76 61 Q0 126 -76 61 Q-89 45 -184 0" fill="white"/></g>
 <circle r={73*iris} fill="#00a9ed"/>
 <g opacity={iris} style={{filter:'drop-shadow(0 0 '+(glow*27)+'px white)'}}>
 <path d="M-11 -6a22 22 0 1 1 22 0L15 39H-15Z" fill="white"/>
 <circle r={25+glow*54} fill="white" opacity={glow*.3}/>
 </g></svg>
 <div style={A(-81,-26,162,52,{opacity:1-r(t,0,12),overflow:'hidden',borderRadius:5})}>{photo(V,1304*1.19,-1127*1.19,-138*1.19)}</div>
 <div style={A(-190,-190,380,380,{opacity:r(t,63,10)})}>{photo('logo',380)}</div>
 </div>
}
function End({f,vi}){
 const t=f-34,dark=r(t,8,29),word=r(t,64,16,out),split=r(t,94,25,swift),tag=r(t,113,15,out);
 const px=mix(652,1206,r(f,4,28,Easing.inOut(Easing.quad))),py=mix(420,94,r(f,4,28,swift));
 return <AbsoluteFill style={{background:bg}}>
 <AbsoluteFill style={{background:paper,opacity:1-dark}}/>
 {t<43&&<div style={place(view(184,78,1.19),1304,776)}><Vault f={f} mode="end"/></div>}
 <Eye t={t}/>
 {pointer(960+(px-652)*1.19,540+(py-388)*1.19,t,r(f,3,8)*(1-r(t,0,8)))}
 <div style={A(0,467,W,174,{display:'flex',justifyContent:'center',alignItems:'center',fontSize:mix(146,102,split),letterSpacing:'-.047em',color:'white',opacity:word,transform:'translateY('+26*(1-word)+'px)',whiteSpace:'pre'})}>
 <span>Your</span>
 <span style={{display:'block',minWidth:0,width:'calc-size(max-content, size * '+split+')',overflow:'hidden',lineHeight:1.4,opacity:r(t,108,10)}}><span style={{display:'inline-block',transform:'translateY('+28*(1-r(t,99,16,out))+'px)'}}> passwords, Your </span></span>
 <span style={{color:'#4271ff'}}>Safe</span><span>.</span>
 </div>
 <div style={A(0,663,W,240,{textAlign:'center',color:'white',opacity:tag,transform:'translateY('+14*(1-tag)+'px)'})}>
 <div style={{fontSize:39,marginTop:62}}>{vi?'Tải YourSafe cho Windows':'Download YourSafe for Windows'}</div>
 <div style={{fontSize:34,fontWeight:400,color:'#6993ff',marginTop:15}}>yoursafe.vincverse.id.vn/{vi?'home':'home-en'}</div></div>
 {f<18&&<AbsoluteFill style={{opacity:1-r(f,0,15,swift),background:paper,transform:'translateY('+r(f,0,16,swift)*185+'px)'}}><Tour f={239} vi={vi}/></AbsoluteFill>}
 </AbsoluteFill>}
export const scenes=[Opening,Hub,Find,Edit,Tour,End];
const Movie=({lang})=>{
const f=useCurrentFrame();const i=shots.findIndex(a=>f<a.from+a.duration),Scene=scenes[i];
const [wait]=React.useState(()=>delayRender('YourSafe typefaces'));
React.useEffect(()=>{Promise.all([400,700].map(async w=>{const face=new FontFace('Be','url("'+staticFile('BeVietnamPro-'+(w===700?'Bold':'Regular')+'.ttf')+'")',{weight:String(w),unicodeRange:'U+0000-024F,U+0300-036F,U+1E00-1EFF,U+2000-206F'});document.fonts.add(await face.load())})).then(()=>continueRender(wait)).catch(cancelRender)},[]);
const vi=lang==='vi', local=f-shots[i].from;

const p=r(f,260,15,swift);
return <AbsoluteFill style={{background:paper,fontFamily:'Be, sans-serif',fontWeight:700,color:ink,overflow:'hidden'}}><style>{'*{box-sizing:border-box}'}</style>
{p>0&&p<1?<><Hub f={119} vi={vi}/><AbsoluteFill style={{background:paper,clipPath:'inset('+(380*(1-p))+'px '+(744*(1-p))+'px round 40px)',opacity:r(p,0,.3)}}><Find f={0} vi={vi}/></AbsoluteFill></>:<Scene f={local} vi={vi}/>}</AbsoluteFill>};
registerRoot(()=> <Composition id="YourSafe" width={W} height={H} fps={30} durationInFrames={990} component={Movie} defaultProps={{lang:'vi'}}/>);
