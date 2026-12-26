// Harmoni DSP core: float processing, header-only, no allocations in Process().
#pragma once
#include <cmath>
#include <vector>
#include <algorithm>
#include <cstring>

namespace harmoni {

constexpr double kPi = 3.14159265358979323846;
constexpr int kBands = 10;
constexpr double kFreqs[kBands] = {32, 64, 125, 250, 500, 1000, 2000, 4000, 8000, 16000};

struct Biquad {
    double b0=1,b1=0,b2=0,a1=0,a2=0, z1=0,z2=0;
    // RBJ peaking EQ
    void SetPeaking(double fs, double f0, double gainDb, double q) {
        double A = std::pow(10.0, gainDb/40.0);
        double w0 = 2*kPi*f0/fs, al = std::sin(w0)/(2*q), c = std::cos(w0);
        double a0 = 1+al/A;
        b0=(1+al*A)/a0; b1=(-2*c)/a0; b2=(1-al*A)/a0; a1=(-2*c)/a0; a2=(1-al/A)/a0;
    }
    void SetLowpass(double fs, double f0, double q=0.7071) {
        double w0=2*kPi*f0/fs, al=std::sin(w0)/(2*q), c=std::cos(w0), a0=1+al;
        b0=(1-c)/2/a0; b1=(1-c)/a0; b2=(1-c)/2/a0; a1=-2*c/a0; a2=(1-al)/a0;
    }
    inline float Process(float x) { // transposed direct form II, double state
        double y = b0*x + z1;
        z1 = b1*x - a1*y + z2;
        z2 = b2*x - a2*y;
        return (float)y;
    }
    void Reset(){z1=z2=0;}
};

// Smoothly ramped parameter (avoids zipper noise / clicks).
struct Smoothed {
    double cur=0, target=0, coef=0;
    void Init(double fs, double ms, double v){ coef=1.0-std::exp(-1.0/(fs*ms*0.001)); cur=target=v; }
    inline double Next(){ cur += (target-cur)*coef; return cur; }
};

class Equalizer {
public:
    void Init(double fs, int ch) {
        fs_=fs; ch_=std::clamp(ch,1,8);
        for (int b=0;b<kBands;b++){ gain_[b]=0; tgt_[b]=0; for(int c=0;c<8;c++) f_[b][c].Reset(); }
        headroom_.Init(fs, 50, 1.0);
        enabled_=false; mix_.Init(fs, 20, 0.0);
    }
    void SetEnabled(bool e){ enabled_=e; mix_.target = e?1.0:0.0; }
    void SetGain(int band, double db){ tgt_[band]=std::clamp(db,-12.0,12.0); dirty_=true; }
    void Reset(){ for(int b=0;b<kBands;b++) tgt_[b]=0; dirty_=true; }
    void SetCompensation(double c){ comp_=std::clamp(c,0.0,1.0); first_=true; }
    bool Enabled() const { return enabled_; }

    // Process interleaved float buffer in place.
    void Process(float* buf, int frames) {
        if (!enabled_ && mix_.cur < 1e-6 && mix_.target==0.0) return; // bit-exact bypass
        const int kBlock = 32;
        for (int off=0; off<frames; off+=kBlock) {
            int n = std::min(kBlock, frames-off);
            UpdateCoeffs();
            for (int i=0;i<n;i++) {
                double mix = mix_.Next(), hr = headroom_.Next();
                for (int c=0;c<ch_;c++) {
                    float* p = &buf[(off+i)*ch_+c];
                    float dry=*p, x=dry;
                    for (int b=0;b<kBands;b++) x = f_[b][c].Process(x);
                    *p = (float)(dry*(1.0-mix) + x*hr*mix);
                }
            }
        }
    }
private:
    void UpdateCoeffs() {
        bool changed=false;
        for (int b=0;b<kBands;b++) {
            double d = tgt_[b]-gain_[b];
            if (std::fabs(d) > 1e-4) { gain_[b] += d*0.05; changed=true; }  // slew toward target
            else if (gain_[b]!=tgt_[b]) { gain_[b]=tgt_[b]; changed=true; }
        }
        if (!changed && !first_) return;
        first_=false;
        double maxBoost=0;
        for (int b=0;b<kBands;b++) {
            for (int c=0;c<8;c++) f_[b][c].SetPeaking(fs_, kFreqs[b], gain_[b], 1.41);
            maxBoost = std::max(maxBoost, gain_[b]);
        }
        // Headroom = measured peak of the combined response (not just max band).
        double peak=0;
        for (int k=0;k<256;k++) {
            double f = 20.0*std::pow(1000.0, k/255.0);
            peak = std::max(peak, Response(f));
        }
        headroom_.target = peak>1.0 ? std::pow(peak,-comp_) : 1.0;
    }
    double Response(double f) const {
        double w=2*kPi*f/fs_, cw=std::cos(w), sw=std::sin(w), c2=std::cos(2*w), s2=std::sin(2*w);
        double mag=1;
        for (int b=0;b<kBands;b++) {
            const Biquad& q=f_[b][0];
            double nr=q.b0+q.b1*cw+q.b2*c2, ni=-(q.b1*sw+q.b2*s2);
            double dr=1+q.a1*cw+q.a2*c2, di=-(q.a1*sw+q.a2*s2);
            mag *= std::sqrt((nr*nr+ni*ni)/(dr*dr+di*di));
        }
        return mag;
    }
    double fs_=48000, comp_=1.0; int ch_=2; bool enabled_=false, dirty_=false, first_=true;
    double gain_[kBands], tgt_[kBands];
    Biquad f_[kBands][8];
    Smoothed headroom_, mix_;
};

// Volume Leveler: a loudness maximiser that only ever raises the level. Loud material gets a fixed
// make-up gain, quiet material gets extra lift on top, both growing with the intensity.
// Peaks created by the boost are handled by the look-ahead Limiter at the end of the Chain.
class Leveler {
public:
    void Init(double fs, int ch){ fs_=fs; ch_=ch; env_=1e-4; gain_=1.0; mix_.Init(fs,30,0.0); amount_=0.5; }
    void SetEnabled(bool e){ mix_.target=e?1.0:0.0; }
    bool Enabled() const { return mix_.target>0.5; }
    void SetAmount(double a){ amount_=std::clamp(a,0.0,1.0); }
    void Process(float* buf, int frames) {
        if (mix_.cur<1e-6 && mix_.target==0.0) return;
        const double targetDb = -12.0;                       // level that quiet passages are lifted towards
        const double makeupDb = 8.0*amount_;                 // applied to everything
        const double maxLiftDb = 14.0*amount_;               // extra for quiet passages
        const double ratio = 0.5+0.4*amount_;
        double aAtk = 1.0-std::exp(-1.0/(fs_*0.100));        // level detector
        double aRel = 1.0-std::exp(-1.0/(fs_*1.000));
        double gAtk = 1.0-std::exp(-1.0/(fs_*0.150));        // gain slews: down quickly
        double gRel = 1.0-std::exp(-1.0/(fs_*0.800));        // up gently, no pumping
        for (int i=0;i<frames;i++) {
            double e=0; for(int c=0;c<ch_;c++){ double v=buf[i*ch_+c]; e+=v*v; } e/=ch_;
            env_ += (e-env_)*(e>env_?aAtk:aRel);
            double db = 10.0*std::log10(env_+1e-12);
            double lift = 0.0;
            if (db > -60.0)                                   // noise floor gets no extra lift
                lift = std::clamp((targetDb-db-makeupDb)*ratio, 0.0, maxLiftDb);
            double wantLin = std::pow(10.0, (makeupDb+lift)/20.0);
            gain_ += (wantLin-gain_)*(wantLin<gain_?gAtk:gRel);
            double mix=mix_.Next();
            double g = 1.0+(gain_-1.0)*mix;
            for(int c=0;c<ch_;c++) buf[i*ch_+c]=(float)(buf[i*ch_+c]*g);
        }
    }
private:
    double fs_=48000,env_,gain_,amount_; int ch_=2; Smoothed mix_;
};

// Surround Virtualizer: mid/side widening (bass side kept narrow) plus a small, delayed,
// high-passed cross-feed. Mid is untouched, so mono content keeps its level and balance.
class Surround {
public:
    void Init(double fs, int ch){
        fs_=fs; ch_=ch; mix_.Init(fs,30,0.0); amount_=0.5;
        size_t n=(size_t)(fs*0.001)+4;
        dl_.assign(n,0.f); dr_=dl_; pos_=0; dlen_=(int)(fs*0.0006);
        lpS_.SetLowpass(fs,600); lpL_.SetLowpass(fs,1500); lpR_.SetLowpass(fs,1500);
    }
    void SetEnabled(bool e){ mix_.target=e?1.0:0.0; }
    bool Enabled() const { return mix_.target>0.5; }
    void SetAmount(double a){ amount_=std::clamp(a,0.0,1.0); }
    void Process(float* buf, int frames){
        if (ch_<2 || (mix_.cur<1e-6 && mix_.target==0.0)) return;
        const double sideGain = 1.0+2.0*amount_;     // up to ~+9.5 dB on the side signal
        const double cross = 0.30*amount_;
        const size_t n=dl_.size();
        for(int i=0;i<frames;i++){
            float* pl=&buf[i*ch_]; float* pr=&buf[i*ch_+1];
            double L=*pl, R=*pr, M=0.5*(L+R), S=0.5*(L-R);
            double low=lpS_.Process((float)S);
            double Sw=low+(S-low)*sideGain;           // widen only above ~600 Hz
            dl_[pos_]=(float)L; dr_[pos_]=(float)R;
            size_t rp=(pos_+n-dlen_)%n;
            double xl=dr_[rp], xr=dl_[rp];            // delayed opposite channel
            xl-=lpL_.Process((float)xl);              // high-pass via LP subtraction
            xr-=lpR_.Process((float)xr);
            pos_=(pos_+1)%n;
            double oL=M+Sw-cross*xl, oR=M-Sw-cross*xr;
            double mix=mix_.Next();
            *pl=(float)(L+(oL-L)*mix);
            *pr=(float)(R+(oR-R)*mix);
        }
    }
private:
    double fs_=48000, amount_=0.5; int ch_=2, dlen_=1; size_t pos_=0;
    std::vector<float> dl_, dr_; Biquad lpS_, lpL_, lpR_; Smoothed mix_;
};

// Look-ahead peak limiter. Guarantees |out| <= ceiling. Gain = moving average of a
// release-limited sliding minimum, so reduction is already in place when the peak
// arrives and is smooth (no hard clipping, no zipper). Latency = Latency() samples.
class Limiter {
public:
    void Init(double fs, int ch, double lookaheadMs=1.5, double ceiling=0.98, double releaseMs=60.0) {
        ch_=ch; ceil_=ceiling; N_=std::max(2,(int)std::lround(fs*lookaheadMs/1000.0));
        rel_=1.0-std::exp(-1.0/(fs*releaseMs*0.001));
        dl_.assign((size_t)N_*ch_,0.f); r_.assign(N_,1.0); f_.assign(N_,1.0); Reset();
    }
    int Latency() const { return N_-1; }
    void Reset(){ std::fill(dl_.begin(),dl_.end(),0.f); std::fill(r_.begin(),r_.end(),1.0); std::fill(f_.begin(),f_.end(),1.0); pos_=0; env_=1.0; }
    void Process(float* buf, int frames) {
        for (int i=0;i<frames;i++) {
            float* x=&buf[i*ch_];
            double pk=0; for(int c=0;c<ch_;c++) pk=std::max(pk,(double)std::fabs(x[c]));
            for(int c=0;c<ch_;c++) dl_[(size_t)pos_*ch_+c]=x[c];
            r_[pos_] = pk>ceil_ ? ceil_/pk : 1.0;
            double mn=1.0; for(int k=0;k<N_;k++) mn=std::min(mn,r_[k]);
            env_ = std::min(mn, env_+(1.0-env_)*rel_);
            f_[pos_]=env_;
            double sum=0; for(int k=0;k<N_;k++) sum+=f_[k];
            double g=sum/N_;
            int rp=(pos_+1)%N_;                         // oldest sample = x[t-(N-1)]
            for(int c=0;c<ch_;c++){
                double y=dl_[(size_t)rp*ch_+c]*g;
                x[c]=(float)std::clamp(y,-1.0,1.0);     // safety only; never reached normally
            }
            pos_=(pos_+1)%N_;
        }
    }
private:
    int ch_=2,N_=72,pos_=0; double ceil_=0.98,rel_=0.001,env_=1.0;
    std::vector<float> dl_; std::vector<double> r_,f_;
};

// Full chain: Leveler -> EQ (headroom) -> Surround -> Limiter.
// Nothing enabled => bit-exact bypass (no limiter, no latency).
// Enabling/disabling crossfades over ~10 ms so the limiter's tiny delay never clicks.
class Chain {
public:
    Equalizer eq; Leveler lev; Surround sur; Limiter lim;
    void Init(double fs,int ch){
        ch=std::clamp(ch,1,8); ch_=ch; eq.Init(fs,ch); lev.Init(fs,ch); sur.Init(fs,ch); lim.Init(fs,ch);
        scratch_.assign((size_t)kMax*ch,0.f); mix_.Init(fs,10,0.0);
        eq.SetCompensation(0.5);                         // "Higher volume" mode by default
    }
    void SetFullProtection(bool full){ eq.SetCompensation(full?1.0:0.5); }
    int LatencySamples() const { return lim.Latency(); }
    bool AnyEnabled() const { return eq.Enabled()||lev.Enabled()||sur.Enabled(); }
    void Process(float* b,int n){
        mix_.target = AnyEnabled()?1.0:0.0;
        for(int off=0; off<n; off+=kMax){
            int m=std::min(kMax,n-off); float* p=b+(size_t)off*ch_;
            if(mix_.target==0.0 && mix_.cur<1e-6){ if(wasActive_){lim.Reset();wasActive_=false;} continue; }
            wasActive_=true;
            std::memcpy(scratch_.data(),p,sizeof(float)*(size_t)m*ch_);
            lev.Process(scratch_.data(),m); eq.Process(scratch_.data(),m);
            sur.Process(scratch_.data(),m); lim.Process(scratch_.data(),m);
            for(int i=0;i<m;i++){ double w=mix_.Next();
                for(int c=0;c<ch_;c++){ float d=p[i*ch_+c], q=scratch_[(size_t)i*ch_+c]; p[i*ch_+c]=(float)(d+(q-d)*w); } }
        }
    }
private:
    static constexpr int kMax=1024; int ch_=2; bool wasActive_=false;
    std::vector<float> scratch_; Smoothed mix_;
};

} // namespace harmoni
