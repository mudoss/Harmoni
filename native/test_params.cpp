#include "ParamsFile.h"
#include <cstdio>
#include <thread>
using namespace harmoni;
int main(){ int fails=0; const double fs=48000;
  auto check=[&](const char*n,bool ok){printf("%-58s %s\n",n,ok?"PASS":"FAIL"); if(!ok)fails++;};
  ParamsBlob b{}; for(int i=0;i<kBands;i++) b.eqDb[i]=0; b.eqDb[5]=12; b.flags=kFlagEq|kFlagFullProtection; Seal(b);
  check("Valid blob accepted", Validate(b));
  ParamsBlob c=b; c.eqDb[2]=1.0f; check("Tampered blob rejected (CRC)", !Validate(c));
  ParamsBlob d=b; d.eqDb[0]=20; Seal(d); check("Out-of-range gain rejected", !Validate(d));
  ParamsBlob e=b; e.eqDb[0]=NAN; Seal(e); check("NaN gain rejected", !Validate(e));
  ParamsBlob f=b; f.version=9; Seal(f); f.version=9; check("Wrong version rejected", !Validate(f));
  check("Blob size stable (64 bytes)", sizeof(ParamsBlob)==4*4+10*4+2*4+4);
  { Chain ch; ch.Init(fs,2); ApplyTo(b,ch); const int N=48000*3;
    std::vector<float> t(N*2); for(int i=0;i<N;i++) t[2*i]=t[2*i+1]=0.1f*std::sin(2*kPi*1000*i/fs);
    for(int o=0;o<N;o+=480) ch.Process(t.data()+o*2,480);
    double r=0;int k=0; for(int i=N/2;i<N;i++){r+=t[2*i]*t[2*i];k++;} double g=20*std::log10(std::sqrt(2*r/k)/0.1);
    printf("   applied blob: 1 kHz gain = %.2f dB (full protection -> ~0)\n",g);
    check("ApplyTo drives the chain (EQ on, full protection)", std::fabs(g)<0.6); }
  { Chain ch; ch.Init(fs,6); ch.eq.SetEnabled(true); ch.eq.SetGain(3,9); ch.eq.SetGain(7,-7);
    const int N=48000; std::vector<float> t(N*6);
    for(int i=0;i<N;i++){ float s=0.2f*std::sin(2*kPi*300*i/fs)+0.1f*std::sin(2*kPi*5000*i/fs); for(int c2=0;c2<6;c2++) t[i*6+c2]=s; }
    for(int o=0;o<N;o+=480) ch.Process(t.data()+o*6,480);
    bool same=true; for(int i=0;i<N&&same;i++) for(int c2=1;c2<6;c2++) if(t[i*6+c2]!=t[i*6]) {same=false;break;}
    check("5.1: identical channels stay identical (no shared filter state)", same); }
  { SharedParams sp; ParamsBlob a=b,o{}; uint32_t seen=0; bool ok=true; std::atomic<bool> stop{false};
    std::thread w([&]{ for(uint32_t i=1;i<=20000;i++){ ParamsBlob x=b; x.sequence=i; x.eqDb[0]=(float)(i%12); x.eqDb[9]=(float)(i%12); Seal(x); sp.Write(x);} stop=true; });
    long reads=0; while(!stop||reads==0){ if(sp.TryRead(o,seen)){ reads++; if(!Validate(o)||o.eqDb[0]!=o.eqDb[9]) {ok=false;break;} } }
    w.join(); check("Lock-free handoff never yields a torn snapshot", ok); printf("   (%ld snapshots read)\n",reads); }
  printf("\n%s\n",fails?"SOME TESTS FAILED":"ALL TESTS PASSED"); return fails; }
