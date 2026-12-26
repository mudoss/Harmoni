#include "HarmoniDsp.h"
#include <cstdio>
#include <random>
using namespace harmoni;
static double peakOf(const std::vector<float>& v){double p=0;for(float x:v)p=std::max(p,(double)std::fabs(x));return p;}
int main(){
  const double fs=48000; const int N=48000*4; int fails=0;
  auto check=[&](const char*n,bool ok){printf("%-52s %s\n",n,ok?"PASS":"FAIL"); if(!ok)fails++;};
  std::vector<float> sig(N*2);
  std::mt19937 rng(1); std::uniform_real_distribution<float> u(-1,1);
  for(int i=0;i<N;i++){ float s=0.7f*std::sin(2*kPi*100*i/fs)+0.2f*std::sin(2*kPi*3000*i/fs)+0.02f*u(rng); sig[2*i]=s; sig[2*i+1]=s*0.9f; }

  { Chain c; c.Init(fs,2); auto b=sig; c.Process(b.data(),N);
    check("Bypass is bit-exact when everything is off", b==sig); }

  { Chain c; c.Init(fs,2); c.SetFullProtection(true); c.eq.SetEnabled(true); for(int i=0;i<kBands;i++) c.eq.SetGain(i,12);
    auto b=sig; for(int o=0;o<N;o+=480) c.eq.Process(b.data()+o*2,480);
    double p=peakOf(std::vector<float>(b.begin()+2*fs,b.end()));
    printf("   all bands +12 dB, peak after headroom = %.3f\n",p);
    check("All bands +12 dB does not clip (peak <= 1.0)", p<=1.0); }

  { auto meas=[&](double f){ Chain c; c.Init(fs,2); c.SetFullProtection(true); c.eq.SetEnabled(true); c.eq.SetGain(5,12);
      std::vector<float> t(N*2); for(int i=0;i<N;i++) t[2*i]=t[2*i+1]=0.1f*std::sin(2*kPi*f*i/fs);
      c.eq.Process(t.data(),N); double r=0; int k=0; for(int i=N/2;i<N;i++){r+=t[2*i]*t[2*i];k++;}
      return 20*std::log10(std::sqrt(2*r/k)/0.1); };
    double g1k=meas(1000), g100=meas(100);
    printf("   1 kHz +12: at 1 kHz %.2f dB, at 100 Hz %.2f dB (full headroom compensation)\n",g1k,g100);
    check("Boosted band ends near 0 dB, distant band is cut ~12 dB", std::fabs(g1k)<0.6 && g100<-10.5 && g100>-12.5); }

  { Chain c; c.Init(fs,2); c.SetFullProtection(true); c.eq.SetEnabled(true); c.eq.SetGain(3,6);
    auto b=sig; bool nan=false; double maxStep=0; float prev=0;
    for(int o=0;o<N;o+=256){ c.eq.SetGain(3,(o/256)%2?-6:6); c.eq.Process(b.data()+o*2,256);}
    for(float x:b){ if(!std::isfinite(x))nan=true; maxStep=std::max(maxStep,(double)std::fabs(x-prev)); prev=x; }
    printf("   rapid gain toggling, max sample step = %.3f\n",maxStep);
    check("Rapid EQ changes: finite output, no large discontinuities", !nan && maxStep<0.35); }

  { Chain c; c.Init(fs,2); c.lev.SetEnabled(true); c.lev.SetAmount(0.7);
    std::vector<float> t(N*2*2);
    for(int i=0;i<N*2;i++){ float a=(i<N)?0.03f:0.6f; t[2*i]=t[2*i+1]=a*std::sin(2*kPi*500*i/fs); }
    auto r=[&](int s,int e){double x=0;for(int i=s;i<e;i++)x+=t[2*i]*t[2*i];return 10*std::log10(x/(e-s)+1e-12);};
    double qBefore=r(N/2,N), lBefore=r(N+N/2,2*N);
    c.Process(t.data(),N*2);   // full chain: the limiter catches the boosted peaks
    double qA=r(N/2,N), lA=r(N+N/2,2*N); 
    printf("   level gap before %.1f dB -> after %.1f dB\n",lBefore-qBefore,lA-qA);
    check("Leveler reduces loud/quiet difference", (lA-qA) < (lBefore-qBefore)-3);
    check("Leveler never makes quiet or loud material quieter", qA>=qBefore && lA>=lBefore-0.5);
    check("Leveler output never exceeds 1.0", peakOf(t)<=1.0); }

  { Chain c; c.Init(fs,2); c.sur.SetEnabled(true); c.sur.SetAmount(1.0);
    auto b=sig; c.sur.Process(b.data(),N);
    double e0=0,e1=0; for(int i=N/2;i<N;i++){e0+=sig[2*i]*sig[2*i]+sig[2*i+1]*sig[2*i+1]; e1+=b[2*i]*b[2*i]+b[2*i+1]*b[2*i+1];}
    double d=10*std::log10(e1/e0); bool fin=true; for(float x:b) if(!std::isfinite(x)) fin=false;
    printf("   surround energy change = %.2f dB\n",d);
    check("Surround: finite, level within +-2 dB", fin && std::fabs(d)<2.0); }
  { Limiter L; L.Init(fs,2); int D=L.Latency();
    std::vector<float> in(N*2),o; for(int i=0;i<N;i++) in[2*i]=in[2*i+1]=0.5f*std::sin(2*kPi*440*i/fs);
    o=in; L.Process(o.data(),N); bool same=true; for(int i=0;i+D<N;i++) if(o[2*(i+D)]!=in[2*i]) {same=false;break;}
    check("Limiter is transparent below ceiling (exact, delayed)", same); }
  { Limiter L; L.Init(fs,2); std::vector<float> o(N*2); 
    for(int i=0;i<N;i++){ double e=std::clamp((i-N/3.0)/100.0,0.0,1.0)*std::clamp((N/3.0+4000-i)/100.0,0.0,1.0); float a=(float)(0.3+1.3*e); o[2*i]=o[2*i+1]=a*std::sin(2*kPi*100*i/fs); }
    L.Process(o.data(),N); double pk=peakOf(o),st=0; float pr=0; for(float x:o){st=std::max(st,(double)std::fabs(x-pr));pr=x;}
    printf("   limiter peak=%.4f max step=%.3f\n",pk,st);
    check("Limiter holds ceiling (<=0.98) with smooth gain (no hard edges)", pk<=0.9801 && st<0.06); }
  { auto meas=[&](bool full){ Chain c; c.Init(fs,2); c.SetFullProtection(full); c.eq.SetEnabled(true); c.eq.SetGain(5,12);
      std::vector<float> t(N*2); for(int i=0;i<N;i++) t[2*i]=t[2*i+1]=0.1f*std::sin(2*kPi*1000*i/fs);
      for(int o=0;o<N;o+=480) c.Process(t.data()+o*2,480);
      double r=0;int k=0; for(int i=N/2;i<N;i++){r+=t[2*i]*t[2*i];k++;} return 20*std::log10(std::sqrt(2*r/k)/0.1); };
    double hi=meas(false), full=meas(true);
    printf("   1 kHz +12 dB: higher-volume mode %.2f dB, full protection %.2f dB\n",hi,full);
    check("Higher-volume mode is ~+6 dB louder than full protection", hi-full>5.0 && hi-full<7.0); }
  { Chain c; c.Init(fs,2); c.eq.SetEnabled(true); for(int i=0;i<kBands;i++) c.eq.SetGain(i,12);
    std::vector<float> t(N*2); for(int i=0;i<N;i++){ float s=0.9f*(0.6f*std::sin(2*kPi*80*i/fs)+0.4f*std::sin(2*kPi*2500*i/fs)); t[2*i]=t[2*i+1]=s; }
    bool fin=true; for(int o=0;o<N;o+=480) c.Process(t.data()+o*2,480); for(float x:t) if(!std::isfinite(x)) fin=false;
    double pk=peakOf(t); printf("   loud signal, all bands +12, higher-volume mode: peak=%.4f\n",pk);
    check("Chain never clips even in higher-volume mode", fin && pk<=1.0); }
  { Chain c; c.Init(fs,2); std::vector<float> in(N*2); for(int i=0;i<N;i++) in[2*i]=in[2*i+1]=0.3f*std::sin(2*kPi*440*i/fs);
    auto o=in; double st=0; float pr=0; 
    for(int off=0;off<N;off+=480){ int blk=off/480; c.eq.SetEnabled(blk%100>=20 && blk%100<70); c.eq.SetGain(5,6); c.Process(o.data()+off*2,480); }
    for(float x:o){ st=std::max(st,(double)std::fabs(x-pr)); pr=x; }
    printf("   enable/disable toggling, max step=%.3f\n",st);
    check("Enable/disable toggling has no clicks", st<0.08);
    Chain d; d.Init(fs,2); auto o2=in; d.eq.SetEnabled(true); d.eq.SetGain(5,6);
    for(int off=0;off<N/2;off+=480) d.Process(o2.data()+off*2,480);
    d.eq.SetEnabled(false); for(int off=N/2-N/2%480; off+480<=N; off+=480) d.Process(o2.data()+off*2,480);
    bool ex=true; for(int i=N-N/8;i<N-480;i++) if(o2[2*i]!=in[2*i]) {ex=false;break;}
    check("After disabling everything, signal is bit-exact again", ex); }

  printf("\n%s\n", fails?"SOME TESTS FAILED":"ALL TESTS PASSED"); return fails;
}
