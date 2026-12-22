#include <metal_stdlib>
using namespace metal;
struct Args { float2 size; float t; int scene; };

float h11(float p){ p=fract(p*.1031); p*=p+33.33; p*=p+p; return fract(p); }
float h21(float2 p){ float3 q=fract(float3(p.xyx)*.1031); q+=dot(q,q.yzx+33.33); return fract((q.x+q.y)*q.z); }
float2 h22(float2 p){ float3 q=fract(float3(p.xyx)*float3(.1031,.1030,.0973)); q+=dot(q,q.yzx+33.33); return fract((q.xx+q.yz)*q.zy); }
float vn(float2 p){ float2 i=floor(p),f=fract(p); f=f*f*(3-2*f);
  return mix(mix(h21(i),h21(i+float2(1,0)),f.x),mix(h21(i+float2(0,1)),h21(i+float2(1,1)),f.x),f.y); }
float fbm(float2 p,int o){ float a=.5,s=0; float2x2 m=float2x2(float2(1.6,1.2),float2(-1.2,1.6));
  for(int i=0;i<o;i++){ s+=a*vn(p); p=m*p; a*=.5; } return s; }
float ridge(float x,float seed,float f,int o){ return fbm(float2(x*f+seed*17.3,seed*5.1),o); }
float3 stars(float2 p,float t,float dens){ float2 g=p*60.; float2 i=floor(g),f=fract(g)-.5; float r=h21(i);
  if(r<1.-dens) return 0; float2 o=(h22(i)-.5)*.7; float tw=.65+.35*sin(t*(1.+3.*h21(i+7.))+r*40.);
  return float3(.85,.92,1.)*smoothstep(.09,.0,length(f-o))*tw*(.35+.65*h21(i+3.)); }

// one pine tree: height h, standing at the origin
float pine(float2 q,float h){ if(q.y<0||q.y>h) return 0; float v=q.y/h; float tier=fract(v*7.);
  float w=(1.-v)*h*.23*(1.-.38*tier); w=max(w,v<.08?h*.025:0.); return smoothstep(.0016,-.0016,abs(q.x)-w); }
float forest(float2 p,float ground,float cell,float hmin,float hmax,float seed,float2 gap=float2(-9,0),bool patchy=false){ float m=0;
  for(int k=-1;k<=1;k++){ float id=floor(p.x/cell)+k; float r=h11(id*1.7+seed*31.),r2=h11(id*3.1+seed*11.);
    float x=(id+.5+(r-.5)*.7)*cell; if(abs(x-gap.x)<gap.y||(patchy&&vn(float2(x*2.3,3.))<.35)) continue; m=max(m,pine(float2(p.x-x,p.y-ground),mix(hmin,hmax,r2))); } return m; }

// ---------- hot-air balloons at sunrise
float4 balloon(float2 q,float3 a,float3 b,float bands,float glow){ // q in balloon radii
  float w; if(q.y>1.||q.y<-1.75) return 0;
  if(q.y>-.25) w=sqrt(max(0.,1.-q.y*q.y)); else w=mix(.17,.968,smoothstep(-1.25,-.25,q.y)*.55+.45*clamp((q.y+1.25),0.,1.));
  if(q.y>-1.25){ float e=abs(q.x)-w; if(e>.03) return 0; float s=clamp(q.x/max(w,.001),-1.,1.);
    float u=asin(s)/3.14159+.5; float band=step(.5,fract(u*bands)); float3 c=mix(a,b,band);
    float ring=smoothstep(.02,.0,abs(q.y+.1)-.13); c=mix(c,mix(b,a,band),ring);
    float3 n=normalize(float3(s,q.y*.9,sqrt(max(0.,1.-s*s))*.9)); float l=.5+.6*max(0.,dot(n,normalize(float3(-.75,.35,.45))));
    c*=l; c+=float3(1.,.55,.2)*glow*.55*smoothstep(.3,-1.25,q.y); c*=1.-.16*smoothstep(.5,.0,abs(fract(u*bands*2.)-.0)*8.);
    return float4(c,smoothstep(.02,-.01,e)); }
  if(q.y<-1.48 && abs(q.x)<.15 && q.y>-1.72) return float4(float3(.36,.22,.12)*(.7+.5*step(.5,fract(q.y*22.))),1.);
  if(q.y>=-1.48 && (abs(abs(q.x)-.13)<.012)) return float4(.16,.12,.1,1.);
  return 0; }
float3 balloons(float2 p,float t,float A){ float y=p.y; float2 sun=float2(A*.24,.37);
  float3 c=mix(float3(1.,.74,.50),float3(.93,.66,.62),smoothstep(.3,.5,y)); c=mix(c,float3(.45,.60,.86),smoothstep(.42,.80,y)); c=mix(c,float3(.22,.40,.74),smoothstep(.72,1.05,y));
  float ds=length(p-sun); c+=float3(1.,.62,.28)*exp(-ds*4.2)*.75+float3(1.,.9,.7)*smoothstep(.052,.045,ds);
  float cl=fbm(float2(p.x*1.5-t*.008,y*6.5),6); cl=smoothstep(.50,.78,cl)*smoothstep(.40,.62,y); c=mix(c,mix(float3(1.,.80,.68),float3(1.,.95,.92),smoothstep(.45,.9,y)),cl*.75);
  float3 far=float3(.74,.60,.68), near=float3(.10,.19,.15);
  for(int i=0;i<3;i++){ float k=i/4.; float b=.39-.052*i+.16*(ridge(p.x+t*.0015*i,1.+i,1.1+.5*i,6)-.45); float m=smoothstep(.0015,-.0015,y-b); float3 hc=mix(far,near,pow(k,.8)); float mist=smoothstep(b-.15,b,y); hc=mix(mix(hc,float3(1.,.80,.66),.55-.4*k),hc,mist); c=mix(c,hc,m); }
  const float4 L[9]={float4(.17,.66,.030,1),float4(.90,.80,.034,2),float4(.62,.85,.040,0),float4(.32,.52,.036,3),float4(.77,.56,.050,1),float4(.08,.84,.056,2),float4(.47,.67,.112,0),float4(.93,.44,.078,3),float4(.24,.28,.090,4)};
  const float3 C[10]={float3(.93,.22,.18),float3(1.,.82,.24),float3(.10,.42,.78),float3(.98,.96,.90),float3(.98,.50,.12),float3(.99,.93,.80),float3(.52,.20,.62),float3(1.,.62,.55),float3(.07,.55,.50),float3(1.,.86,.36)};
  for(int i=0;i<9;i++){ float4 b=L[i]; float r=b.z; float2 o=float2(b.x*A+t*.0016*(1.+r*14.),b.y+.012*sin(t*.16+i*2.1)+t*.0004*(i%3)); o.x=fmod(o.x+.3,A+.6)-.3;
    int ci=int(b.w)*2; float g=smoothstep(.55,.95,sin(t*.7+i*1.9)); float4 q=balloon((p-o)/r,C[ci],C[ci+1],6.+2.*(i%3),g); float haze=smoothstep(.09,.03,r)*.42; c=mix(c,mix(q.rgb,float3(.96,.74,.66),haze),q.a); }
  float g=.075+.07*(ridge(p.x+t*.006,9.,1.5,6)-.4); float m=smoothstep(.0015,-.0015,y-g); c=mix(c,float3(.07,.12,.09)+float3(.10,.07,.02)*smoothstep(g-.03,g,y),m);
  float f=forest(p+float2(t*.006,0),g-.012,.034,.035,.10,4.); c=mix(c,float3(.05,.09,.075),f); return c; }

// ---------- fireworks over a city by the water
float3 burst(float2 p,float2 o,float age,float seed,float R){ if(age<0||age>2.6) return 0; float2 d=p-o-float2(0,-.055*age*age); float L=length(d); float r=R*(1.-exp(-2.6*age)); if(L>r*1.35+.03) return float3(1.,.9,.8)*.0;
  float3 a=.55+.45*cos(6.283*(h11(seed*7.7)+float3(0,.33,.67))); float3 b=.6+.4*cos(6.283*(h11(seed*3.3+2.)+float3(0,.33,.67))); float3 s=0; float fade=exp(-.75*age)*smoothstep(2.6,1.7,age);
  for(int k=0;k<64;k++){ float u=h11(k*1.31+seed*9.),v=h11(k*2.17+seed*5.); float an=6.283*(k/64.+u*.03); float rr=r*(.45+.55*sqrt(v)); float2 dir=float2(cos(an),sin(an)); float2 e=dir*rr; float2 q=d-e;
    float along=clamp(dot(q,-dir),0.,r*.20); float w=length(q+dir*along); float tw=.6+.4*sin(age*30.+k*4.); s+=mix(a,b,v)*(.000034/(w*w+.0000070))*(1.-along/(r*.24+.001))*tw; }
  return s*fade*1.7+a*exp(-L*7./R*.35)*exp(-3.0*age)*.8; }
float3 citysky(float2 p,float t,float A,thread float3 &light){ float y=p.y; float3 c=mix(float3(.24,.13,.30),float3(.035,.045,.13),smoothstep(.34,.86,y)); c+=float3(.55,.26,.16)*exp(-(y-.33)*10.)*.42*step(.33,y); c+=stars(p,t,.10)*smoothstep(.5,.8,y);
  light=0; for(int k=0;k<6;k++){ float T=3.4+.37*k; float n=floor((t+k*1.13)/T); float age=fmod(t+k*1.13,T)-.75; float s=n*13.+k*3.7; float2 o=float2(A*(.12+.76*h11(s+1.)),.60+.26*h11(s+2.)); float R=.19+.14*h11(s+3.);
    if(age<0){ float q=(age+.75)/.75; float2 z=float2(o.x+.02*sin(q*9.),mix(.36,o.y,1.-(1.-q)*(1.-q))); c+=float3(1.,.8,.5)*.000022/(dot(p-z,p-z)+.000012); }
    float3 b=burst(p,o,age,s,R); c+=b; if(age>=0) light+=(.55+.45*cos(6.283*(h11(s*7.7)+float3(0,.33,.67))))*exp(-2.4*age)*.5; }
  float smoke=fbm(float2(p.x*2.-t*.03,y*3.),5); c+=light*.09*smoke*smoothstep(.9,.4,y);
  for(int L=0;L<2;L++){ float cell=L==0?.052:.078; float id=floor(p.x/cell); float r=h11(id*1.9+L*41.),r2=h11(id*4.3+L*17.); float top=.34+(L==0?.05+.20*r*r:.02+.15*r*r2)*(1.-.35*abs(p.x/A-.5)); float2 f=float2(fract(p.x/cell),(y-.33)); float in=step(.04,f.x)*step(f.x,.97)*step(y,top)*step(.33,y);
    float3 bc=L==0?float3(.085,.08,.15):float3(.045,.045,.085); bc+=light*.05; float2 wg=float2(f.x*(L==0?6.:8.),(y-.33)*(L==0?120.:105.)); float2 wi=floor(wg),wf=fract(wg); float on=step(.60,h21(wi+id*13.7+L*7.)); float win=step(.22,wf.x)*step(wf.x,.78)*step(.25,wf.y)*step(wf.y,.75); bc+=on*win*mix(float3(1.,.74,.38),float3(.72,.86,1.),step(.8,h21(wi+id*3.1)))*(.45+.4*h21(wi*1.7+id)); c=mix(c,bc,in); }
  return c; }
float3 fireworks(float2 p,float t,float A){ float3 li; float w=.33; if(p.y>=w) return citysky(p,t,A,li); float d=w-p.y; float rip=(fbm(float2(p.x*7.,d*70./(1.+d*4.)-t*.9),3)-.45)*(.018+.12*d); float2 q=float2(p.x+rip,w+d*1.08+rip*.6);
  float3 c=citysky(q,t,A,li)*float3(.55,.60,.72)*(1.-d*1.1); return c+float3(.01,.015,.035); }

// ---------- northern lights
float3 aurorasky(float2 p,float t){ float y=p.y; float3 c=mix(float3(.045,.13,.19),float3(.012,.026,.085),smoothstep(.36,.95,y)); c+=stars(p,t,.16)*smoothstep(.38,.6,y);
  for(int i=0;i<4;i++){ float s=i; float b=.50+.095*s+.085*sin(p.x*1.5+s*1.9+t*.09)+.24*(fbm(float2(p.x*1.1+s*3.,t*.05+s*2.),4)-.48); float d=y-b; float ray=.25+.95*fbm(float2(p.x*17.+s*9.+sin(t*.21+s)*1.2,t*.14+s*3.),3); float v=d>0?exp(-d*(5.2+1.3*s)):exp(d*42.); float3 k=mix(float3(.12,1.,.52),float3(.52,.24,.98),smoothstep(.02,.36,d)); c+=k*v*ray*(.62-.10*s); } return c; }
float3 auroraland(float2 p,float t){ float3 c=aurorasky(p,t); float y=p.y; float glow=.55+.12*sin(t*.3);
  for(int i=0;i<2;i++){ float r=ridge(p.x,3.+i*2.,1.5+i,7); float b=.37+(i==0?.30:.20)*(r-.36); float m=smoothstep(.0014,-.0014,y-b); float sn=fbm(float2(p.x*9.+i*4.,(b-y)*24.),5); float snow=smoothstep(.40,.78,sn+(y-.40)*1.1)*.8; float3 k=mix(float3(.035,.06,.10),float3(.36,.62,.62)*glow,snow*(i==0?.75:.95)); k=mix(k,float3(.06,.20,.22),i==0?.38:.1); c=mix(c,k,m); }
  return c; }
float3 aurora(float2 p,float t,float A){ float w=.30; float3 c; if(p.y>=w) c=auroraland(p,t); else { float d=w-p.y; float rip=(vn(float2(p.x*9.,d*90.-t*.6))-.5)*(.004+.05*d); c=auroraland(float2(p.x+rip,w+d*1.05+rip),t)*float3(.50,.66,.74)*(1.-.9*d); c+=.018*smoothstep(.75,1.,vn(float2(p.x*26.,d*160.-t))); }
  float s=.300+.010*(ridge(p.x,7.,5.,4)-.5); c=mix(c,float3(.012,.03,.045),smoothstep(.006,.0,abs(p.y-s)-.006)); float f=forest(p,s-.004,.021,.022,.085,2.,float2(-9,0),true); c=mix(c,float3(.010,.026,.038),f); return c; }

// ---------- evening at the lake
float3 dusk(float2 p,float t,float A){ float y=p.y; float2 sun=float2(A*.60,.435); float3 c=mix(float3(1.,.60,.24),float3(.93,.35,.33),smoothstep(.38,.56,y)); c=mix(c,float3(.46,.23,.50),smoothstep(.50,.76,y)); c=mix(c,float3(.12,.13,.36),smoothstep(.70,1.05,y));
  float d=length(p-sun); c+=float3(1.,.55,.18)*exp(-d*3.6)*.75; c=mix(c,float3(1.,.93,.72),smoothstep(.062,.056,d));
  float n=fbm(float2(p.x*1.15-t*.007,y*8.),7); float k=smoothstep(.50,.74,n)*smoothstep(.44,.60,y); float3 lit=mix(float3(1.,.58,.30),float3(.72,.32,.46),smoothstep(.5,.95,y)); c=mix(c,lit*(1.15-.55*smoothstep(.55,.85,n)),k*.85);
  for(int i=0;i<3;i++){ float b=.405-.012*i+(.21-.05*i)*(ridge(p.x+i*2.,11.+i,1.2+.6*i,7)-.40); float m=smoothstep(.0014,-.0014,y-b); float3 hc=mix(float3(.60,.28,.36),float3(.13,.08,.17),i/2.); hc+=float3(.55,.24,.08)*exp(-abs(p.x-sun.x)*2.2)*(.42-.14*i); c=mix(c,hc,m); } return c; }
float3 lake(float2 p,float t,float A){ float w=.37; float3 c; if(p.y>=w) c=dusk(p,t,A); else { float d=w-p.y; float z=1./(d+.035); float r=(fbm(float2(p.x*z*1.6,z*2.4+t*.55),4)-.47); float2 q=float2(p.x+r*.05*(1.+3.*d),w+d*.95+abs(r)*.10); c=dusk(q,t,A)*float3(.86,.74,.80)*(1.-.75*d); float gl=smoothstep(.57,.76,fbm(float2(p.x*z*4.2,z*7.+t*1.2),3))*exp(-abs(p.x-A*.60)*(3.2+6.*(1.-d*2.))); c+=float3(1.,.72,.36)*gl*.95; }
  float2 b=float2(A*.31+t*.0042,.352+.0014*sin(t*.9)); float2 q=(p-b)/.092; float hull=step(abs(q.x),.62+.25*q.y)*step(-.16,q.y)*step(q.y,.02); float main=step(.02,q.x)*step(.08,q.y)*step(q.x/.52+(q.y-.08)/1.55,1.); float jib=step(q.x,-.03)*step(.08,q.y)*step(-q.x/.42+(q.y-.08)/1.30,1.); float mast=step(abs(q.x+.004),.012)*step(0.,q.y)*step(q.y,1.72);
  c=mix(c,float3(.09,.05,.11),max(hull,mast)); c=mix(c,float3(.98,.70,.50)*(.80+.2*q.y),main); c=mix(c,float3(.86,.52,.44)*(.80+.2*q.y),jib); float2 m=(p-b)/float2(.092,.092); if(m.y<-.16&&m.y>-1.2&&p.y<w){ float s=step(abs(m.x+.12*sin(m.y*24.+t*2.4)),.5*(1.+m.y*.72)); c=mix(c,float3(.16,.08,.14),s*.42*smoothstep(-1.2,-.16,m.y)); } return c; }

// ---------- first snow
float3 snowfall(float2 p,float t,float A){ float y=p.y; float3 c=mix(float3(.74,.62,.70),float3(.30,.38,.58),smoothstep(.40,.82,y)); c=mix(c,float3(.16,.22,.42),smoothstep(.75,1.05,y)); c+=float3(.35,.18,.08)*exp(-abs(y-.43)*9.)*.55;
  for(int i=0;i<4;i++){ float g=.47-.055*i+.055*(ridge(p.x,21.+i,1.4+i*.5,5)-.45); float3 hc=mix(float3(.50,.54,.68),float3(.075,.13,.19),i/3.); float f=forest(p,g-.01,.040+.022*i,.06+.032*i,.13+.062*i,30.+i); float sn=smoothstep(.50,.70,vn(p*float2(70.,95.)+i*9.)); c=mix(c,mix(hc,float3(.80,.86,.96),sn*(.16+.16*i)),f); float m=smoothstep(.002,-.002,y-g); c=mix(c,mix(float3(.72,.76,.88),float3(.62,.72,.90),i/3.),m); }
  float g=.255+.03*(ridge(p.x,40.,1.2,4)-.4)+.018*sin(p.x*2.2); float2 h=(p-float2(A*.60,.250))/.115; float wall=step(abs(h.x),1.)*step(0.,h.y)*step(h.y,.86); float roofy=.86+.80*(1.-abs(h.x)/1.22); float roof=step(abs(h.x),1.22)*step(.80,h.y)*step(h.y,roofy); float cap=roof*step(roofy-.20,h.y); float chim=step(abs(h.x-.62),.12)*step(.9,h.y)*step(h.y,1.72);
  c=mix(c,float3(.20,.13,.11),chim); c=mix(c,float3(.30,.17,.11)*(.75+.25*step(.12,fract(h.y*7.))),wall); c=mix(c,float3(.24,.14,.11),roof); c=mix(c,float3(.92,.95,1.),cap); float2 wv=abs(fract(float2(h.x*1.05+.5,0)).xx-.5); float win=step(abs(abs(h.x)-.55),.20)*step(abs(h.y-.45),.20); float bar=step(abs(abs(abs(h.x)-.55)),.018)+step(abs(h.y-.45),.018); c=mix(c,float3(1.,.78,.36)*(1.05+.05*sin(t*7.)),win*(1.-min(bar,1.))); float door=step(abs(h.x),.16)*step(h.y,.62)*step(0.,h.y); c=mix(c,float3(.16,.09,.07),door); (void)wv;
  float gl=exp(-length((p-float2(A*.60,.300))*float2(1.,1.5))*7.); c+=float3(1.,.55,.18)*gl*.42; float2 sm=p-float2(A*.60+.071,.445); if(sm.y>0){ float sw=.014+.20*sm.y; float x=sm.x-.10*sm.y-.028*sin(sm.y*17.-t*.7); float s=smoothstep(sw,0.,abs(x))*smoothstep(.36,.02,sm.y)*fbm(float2(x*18.,sm.y*14.-t*.55),4); c=mix(c,float3(.90,.88,.94),s*.85); }
  float m=smoothstep(.002,-.002,y-g); float3 gr=mix(float3(.80,.86,.97),float3(.52,.62,.84),smoothstep(g,g-.26,y)); gr+=float3(1.,.55,.2)*exp(-length((p-float2(A*.60,.20))*float2(1.3,3.))*5.)*.30; gr*=.95+.09*fbm(p*float2(6.,20.),4); c=mix(c,gr,m);
  float nf=forest(p,.035,.30,.34,.62,77.,float2(A*.56,A*.36)); float sn=smoothstep(.45,.68,vn(p*float2(34.,46.)+3.)); c=mix(c,mix(float3(.045,.085,.125),float3(.84,.90,.98),sn*.55),nf);
  for(int L=0;L<5;L++){ float s=7.+5.5*(4-L); float2 q=p*s+float2(.35*t+.4*sin(t*.35+L),t*(1.05+.22*L)*(1.+.1*L)*2.1); float2 i=floor(q),f=fract(q)-.5; float2 o=(h22(i+L*19.)-.5)*.72; float r=(.045+.055*h21(i+L*3.)); float k=smoothstep(r,r*.35,length(f-o))*step(.42,h21(i+L*7.)); c=mix(c,float3(.97,.985,1.),k*(.45+.12*L)); } return c; }

// ---------- night drive
float3 drive(float2 p,float t,float A){ float hz=.47; float x=p.x-A*.5-.03*sin(t*.23); float y=p.y+.002*sin(t*9.)*vn(float2(t*3.,1.)); float3 c=mix(float3(.33,.13,.28),float3(.035,.045,.14),smoothstep(hz,.88,y)); c+=float3(.95,.42,.22)*exp(-abs(y-hz)*13.)*.40; c+=stars(p,t,.12)*smoothstep(.62,.85,y); float sp=t*13.;
  float b=hz+.10*(ridge(p.x,51.,1.7,6)-.32); c=mix(c,float3(.075,.055,.13),smoothstep(.0014,-.0014,y-b)*step(hz,y)); float id=floor(p.x*46.); float tw=hz+.012+.055*h11(id)*exp(-abs(x)*1.7); if(y>hz&&y<tw){ float2 wg=float2(p.x*46.*4.,(y-hz)*220.); float on=step(.55,h21(floor(wg))); c=mix(float3(.05,.045,.10),float3(1.,.72,.40),on*step(.25,fract(wg.x))*step(.3,fract(wg.y))*.85); }
  if(y<hz){ float z=.115/(hz-y); float bend=.055*sin(t*.17)*z*z*.05; float X=(x-bend)*z*8.; float fog=exp(-z*.055); float3 g=float3(.030,.032,.055)+.02*vn(float2(X*3.,z*3.+sp)); float road=smoothstep(3.45,3.35,abs(X)); g=mix(g,float3(.085,.085,.115)*(.86+.28*vn(float2(X*9.,(z+sp*.16)*30.))),road); float edge=smoothstep(.07,.03,abs(abs(X)-3.1)); float dash=smoothstep(.075,.03,abs(X))*step(.5,fract(z*.34+sp*.05*3.)); g=mix(g,float3(.95,.93,.86),edge*.8*fog); g=mix(g,float3(1.,.80,.28),dash*fog); float hl=exp(-pow(abs(X)*.42,2.))*exp(-pow((z-1.1)*.55,2.)); g+=float3(.85,.80,.62)*hl*.34*road; c=mix(float3(.30,.15,.22),g,clamp(fog*1.15,0.,1.)); float rx=(x-.055*0.)*1.; c+=float3(1.,.30,.16)*.05*exp(-abs(rx)*8.)*road*exp(-abs(hz-y)*6.); }
  for(int i=0;i<16;i++){ float z=(i+1)*5.2-fmod(sp*.55,5.2); if(z<.8) continue; float s=1./z; float bend=.055*sin(t*.17)*z*z*.010; for(int k=-1;k<=1;k+=2){ float2 o=float2(A*.5+.03*sin(t*.23)+k*2.55*s+bend*s,hz+1.62*s); float2 d=p-o; float r=.090*s; float2 post=float2(p.x-(A*.5+.03*sin(t*.23)+k*2.95*s+bend*s),p.y); float pm=step(abs(post.x),.028*s)*step(hz-.9*s,p.y)*step(p.y,o.y); c=mix(c,float3(.05,.05,.08),pm*.9); float arm=step(abs(p.y-o.y-.03*s),.02*s)*step(min(o.x,o.x+k*.40*s),p.x)*step(p.x,max(o.x,o.x+k*.40*s)); c=mix(c,float3(.05,.05,.08),arm*.9); float L=length(d); c+=float3(1.,.70,.34)*(smoothstep(r,r*.2,L)*.95+.0022*s*3./(L*L+.0009*s+.00012)*.12); } }
  for(int k=0;k<2;k++){ float z=k==0?4.3+.8*sin(t*.21):9.5+1.6*sin(t*.13+2.); float s=1./z; float lane=k==0?.62:-.02; float2 o=float2(A*.5+.03*sin(t*.23)+lane*s*1.0+(k==0?.0:.0),hz-.62*s); float2 q=(p-o)/s; float body=step(abs(q.x),.44)*step(-.24,q.y)*step(q.y,.12)+step(abs(q.x),.34)*step(.12,q.y)*step(q.y,.36); c=mix(c,float3(.035,.035,.06),min(body,1.)); float win=step(abs(q.x),.28)*step(.15,q.y)*step(q.y,.31); c=mix(c,float3(.16,.12,.20),win); for(int j=-1;j<=1;j+=2){ float2 d=q-float2(j*.33,.0); c+=float3(1.,.10,.07)*(smoothstep(.10,.03,length(d*float2(1.,1.6)))*1.2+.020/(dot(d,d)+.03)*.35); } } return c; }

// ---------- a football match under floodlights
float seg(float2 p,float2 a,float2 b,float r){ float2 d=b-a; float h=clamp(dot(p-a,d)/dot(d,d),0.,1.); return smoothstep(.012,-.004,length(p-a-d*h)-r); }
float4 player(float2 q,float3 shirt,float3 shorts,float3 skin,float run,float face){ if(abs(q.x)>.42||q.y<-.06||q.y>1.04) return 0; float4 c=0; float s=sin(run),k=cos(run);
  float sh=smoothstep(1.,.2,length(q/float2(.30,.05))); c=float4(.0,.05,.0,sh*.45); float2 h1=float2(-.045,.45),h2=float2(.045,.45); float2 n1=h1+float2(.13*s*face,-.21+.03*max(0.,s)),n2=h2+float2(-.13*s*face,-.21+.03*max(0.,-s)); float2 f1=n1+float2((-.07+.07*s)*face,-.21+.09*max(0.,-k)),f2=n2+float2((-.07-.07*s)*face,-.21+.09*max(0.,k));
  float3 sock=mix(shirt,float3(1.),.35); float m; m=max(seg(q,h1,n1,.040),seg(q,h2,n2,.040)); c=mix(c,float4(skin,1.),m); m=max(seg(q,n1,f1,.034),seg(q,n2,f2,.034)); c=mix(c,float4(sock,1.),m); m=max(seg(q,f1,f1+float2(.05*face,0.),.026),seg(q,f2,f2+float2(.05*face,0.),.026)); c=mix(c,float4(.08,.08,.10,1.),m);
  m=max(seg(q,h1+float2(0,.03),h1+(n1-h1)*.55,.062),seg(q,h2+float2(0,.03),h2+(n2-h2)*.55,.062)); c=mix(c,float4(shorts,1.),m); float2 a1=float2(-.10,.75),a2=float2(.10,.75); float2 e1=a1+float2(-.05-.07*s*face,-.12),e2=a2+float2(.05-.07*s*face,-.12); m=max(seg(q,e1,e1+float2(.07*face,.05),.026),seg(q,e2,e2+float2(.07*face,.05),.026)); c=mix(c,float4(skin,1.),m);
  m=seg(q,float2(0,.54),float2(.02*face,.74),.095); m=max(m,max(seg(q,a1,e1,.036),seg(q,a2,e2,.036))); float shade=.78+.30*smoothstep(-.12,.12,q.x); c=mix(c,float4(shirt*shade,1.),m); m=smoothstep(.012,-.004,length((q-float2(.025*face,.915))*float2(1.08,1.))-.068); c=mix(c,float4(skin,1.),m); m*=step(.925+.4*(q.x-.025*face)*face*-1.,q.y); c=mix(c,float4(.13,.08,.06,1.),m); return c; }
float3 matchday(float2 p,float t,float A){ float cx=A*.5+.05*sin(t*.21); float hz=.66,h=.46; float y=p.y; float3 c=mix(float3(.10,.13,.26),float3(.02,.03,.09),smoothstep(.80,1.,y)); float cheer=fract((t-5.)/7.5); float up=smoothstep(.33,.0,cheer);
  float roof=.885+.03*(p.x/A-.5)*(p.x/A-.5); if(y>.56&&y<roof){ float row=(y-.572)/.0165; float ri=floor(row); float cw=.0135; float id=floor(p.x/cw+.5*fmod(ri,2.)); float r=h21(float2(id,ri)),r2=h21(float2(id+31.,ri+7.)); float bob=(.0016+.0052*up)*sin(t*(4.+5.*up)+r*6.28); float2 q=float2((fract(p.x/cw+.5*fmod(ri,2.))-.5)*cw,(fract(row)-.42)*.0165-bob); c=float3(.045,.055,.11); float3 co=r2<.42?float3(.74,.16,.17):r2<.62?float3(.88,.88,.90):r2<.82?float3(.13,.25,.55):float3(.80,.62,.20); float body=smoothstep(.0052,.0038,length((q+float2(0,.0042))*float2(1.,1.1))); c=mix(c,co*.62,body); float hd=smoothstep(.0032,.0022,length(q-float2(0,.0022))); c=mix(c,mix(float3(.80,.60,.46),float3(.42,.28,.20),r),hd); c*=.55+.45*smoothstep(.95,.60,y); float ais=step(abs(fract(p.x/.42)-.5),.022); c=mix(c,float3(.10,.11,.17),ais); }
  if(y>=roof&&y<roof+.022) c=float3(.16,.18,.25);
  for(int k=0;k<4;k++){ float2 o=float2(A*(.10+.265*k),.945); float2 d=abs(p-o)-float2(.055,.016); float b=step(max(d.x,d.y),0.); float cell=step(.18,fract((p.x-o.x)*70.))*step(.15,fract((p.y-o.y)*62.)); c=mix(c,float3(1.,.98,.92)*(.55+.45*cell),b); float L=length((p-o)*float2(.8,1.)); c+=float3(.80,.88,1.)*(.010/(L*L+.012)*.13+.09*exp(-L*5.)); }
  float Z=h/max(hz-y,.001); float X=(p.x-cx)*Z; if(y<.545){ float st=step(.5,fract(Z*1.25+.1)); float3 g=mix(float3(.115,.42,.16),float3(.155,.50,.20),st); g*=.86+.22*fbm(float2(X*7.,Z*18.),4); g*=.72+.42*smoothstep(4.2,1.,Z); g+=float3(.05,.07,.05)*exp(-X*X*.35); float w=.020+.004*Z; float l=0; float box=step(abs(X),1.62)*step(2.25,Z)*step(Z,3.45);
      l=max(l,smoothstep(w,w*.4,abs(Z-3.42))); l=max(l,smoothstep(w,w*.4,abs(Z-2.25))*step(abs(X),1.62)); l=max(l,smoothstep(w*.8,w*.3,abs(abs(X)-1.62))*box); l=max(l,smoothstep(w,w*.4,abs(Z-3.02))*step(abs(X),1.05)); l=max(l,smoothstep(w*.8,w*.3,abs(abs(X)-1.05))*step(3.02,Z)*step(Z,3.42)); l=max(l,smoothstep(.030,.015,length(float2(X,(Z-2.62)*1.)))); l=max(l,smoothstep(w,w*.4,abs(length(float2(X,(Z-2.62)))-.62))*step(Z,2.25)); c=mix(g,float3(.93,.96,.93),l*.88); }
  if(y>=.545&&y<.576){ float id=floor((p.x+.02)/.235); float r=h11(id+4.); float3 b=r<.25?float3(.96,.77,.16):r<.5?float3(.10,.32,.62):r<.75?float3(.90,.91,.93):float3(.76,.17,.19); c=b*(.70+.25*smoothstep(.545,.576,y)); c*=step(.012,fract((p.x+.02)/.235)); }
  { float gz=3.42; float by=hz-h/gz; float2 q=float2((p.x-cx)*gz,(y-by)*gz); float W=.80,H=.56; if(abs(q.x)<W&&q.y>0&&q.y<H){ float2 n=fract(float2(q.x*17.+q.y*2.*sign(q.x),q.y*17.))-.5; float net=max(smoothstep(.44,.49,abs(n.x)),smoothstep(.44,.49,abs(n.y))); c=mix(c*.80,float3(.95),net*.34); } float post=max(step(abs(abs(q.x)-W),.022)*step(0.,q.y)*step(q.y,H+.022),step(abs(q.y-H),.022)*step(abs(q.x),W+.022)); c=mix(c,float3(.97),post); }
  float u=cheer; float fl=clamp((u-.875)/.125,0.,1.); float3 B; float2 shoot=float2(-.42,1.78); if(u<.30){ float q=clamp(u/.05,0.,1.); B=float3(.52,.36*(1.-q*q),3.50); } else if(u<.875){ float q=(u-.30)/.575; q=q*q*(3.-2.*q); float2 s=mix(float2(-1.25,1.30),shoot,q); B=float3(s.x+.03*sin(t*7.),.035*abs(sin(t*7.)),s.y); } else { B=float3(mix(shoot.x,.52,fl),.05+.62*fl*(1.-fl)+.31*fl,mix(shoot.y,3.50,fl)); }
  struct P{ float2 at; int team; float run; float face; }; P P_[8]; float strike=smoothstep(.30,.875,u); float2 st=mix(float2(-1.33,1.25),float2(-.52,1.70),strike*strike*(3.-2.*strike)); if(u<.30) st=mix(float2(-.40,1.90),float2(-.10,2.05),u/.30);
  P_[0]={float2(clamp(.40*sin(t*.9)+(u>.875?.25*fl:0.),-.6,.6),3.32),2,t*5.,1.}; P_[1]={float2(-1.55+.35*sin(t*.31),2.95+.10*sin(t*.4)),1,t*8.,1.}; P_[2]={float2(1.35+.30*sin(t*.27+1.),2.85+.12*sin(t*.37)),0,t*8.+1.,-1.}; P_[3]={float2(.62+.28*sin(t*.36+2.),2.48+.14*sin(t*.3)),1,t*8.5,-1.}; P_[4]={float2(-.72+.22*sin(t*.33+.6),2.35+.10*sin(t*.5)),1,t*9.,-1.}; P_[5]={float2(1.28+.22*sin(t*.29+3.),1.92+.10*sin(t*.42)),0,t*8.+2.,-1.}; P_[6]={st,0,t*10.,1.}; P_[7]={float2(st.x-.62+.06*sin(t*.8),st.y-.08),1,t*10.+1.6,1.};
  bool drawn=false; for(int i=0;i<8;i++){ if(!drawn&&P_[i].at.y<B.z){ drawn=true; float2 o=float2(cx+B.x/B.z,hz-(h-B.y-.035)/B.z); float r=.040/B.z; float2 g=float2(cx+B.x/B.z,hz-h/B.z); c*=1.-.45*smoothstep(1.,.2,length((p-g)/float2(r*1.3,r*.45))); float d=length(p-o); float3 bc=float3(.98)*(.72+.34*smoothstep(-r,r,p.y-o.y)); float sp=smoothstep(.36,.28,length(fract((p-o)/r*1.1+float2(t*2.,0))-.5)); bc=mix(bc,float3(.10),sp*.8); c=mix(c,bc,smoothstep(r,r*.86,d)); }
    float2 at=P_[i].at; float s=.60/at.y; float2 q=float2(p.x-cx-at.x/at.y,p.y-(hz-h/at.y))/s; float3 shirt=P_[i].team==0?float3(.86,.15,.17):P_[i].team==1?float3(.13,.30,.72):float3(.98,.78,.14); float3 sh=P_[i].team==0?float3(.96):P_[i].team==1?float3(.08,.12,.30):float3(.12); float3 sk=i%3==0?float3(.86,.66,.52):i%3==1?float3(.45,.29,.20):float3(.70,.49,.35); float4 k=player(q,shirt,sh,sk,P_[i].run,P_[i].face); c=mix(c,k.rgb,k.a); }
  c+=float3(.55,.62,.75)*.05*smoothstep(.2,.9,y); return c; }

kernel void draw(texture2d<float,access::write> out [[texture(0)]],constant Args &a [[buffer(0)]],constant int &N [[buffer(1)]],uint2 g [[thread_position_in_grid]]){
  float3 sum=0; float A=a.size.x/a.size.y; for(int s=0;s<N;s++){ float2 j=N==4?float2(s&1,s>>1)*.5+.25:float2(s?.75:.25,s?.75:.25); float2 p=float2((g.x+j.x)/a.size.y,1.-(g.y+j.y)/a.size.y); p.x+=.004*sin(a.t*.31); p.y+=.003*sin(a.t*.23+1.); float3 c;
    switch(a.scene){ case 0: c=balloons(p,a.t,A); break; case 1: c=fireworks(p,a.t,A); break; case 2: c=aurora(p,a.t,A); break; case 3: c=lake(p,a.t,A); break; case 4: c=snowfall(p,a.t,A); break; case 6: c=matchday(float2((p.x-A*.5)*.76+A*.5,p.y*.76+.225),a.t,A); break; default: c=drive(p,a.t,A); }
    c=max(c,0.); c=c/(1.+max(0.,max(c.r,max(c.g,c.b))-1.)*.8); sum+=c; }
  sum/=float(N); float2 v=(float2(g)/a.size-.5); sum*=1.-.42*dot(v,v); sum+=(h21(float2(g)+a.t*61.)-.5)/255.; out.write(float4(clamp(sum,0.,1.),1.),g); }
