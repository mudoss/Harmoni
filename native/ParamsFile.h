// Parameter block the app writes and the APO reads (%ProgramData%\Harmoni\params.bin).
// Fixed-size, CRC-protected, validated on read: a bad/partial file is ignored, never applied.
#pragma once
#include <cstdint>
#include <cstddef>
#include <cstring>
#include <cmath>
#include <atomic>
#include <algorithm>
#include "HarmoniDsp.h"

namespace harmoni {
#pragma pack(push,1)
struct ParamsBlob {
    uint32_t magic;          // 'HRMN'
    uint32_t version;        // 1
    uint32_t sequence;       // increments on every write
    uint32_t flags;          // bit0 EQ, bit1 Leveler, bit2 Surround, bit3 Full protection
    float    eqDb[kBands];   // -12..+12
    float    levelerAmount;  // 0..1
    float    surroundAmount; // 0..1
    uint32_t crc;
};
#pragma pack(pop)
constexpr uint32_t kMagic=0x4E4D5248u, kVersion=1u;
enum : uint32_t { kFlagEq=1, kFlagLeveler=2, kFlagSurround=4, kFlagFullProtection=8 };

inline uint32_t Crc32(const void* data, size_t n){
    const uint8_t* p=(const uint8_t*)data; uint32_t c=0xFFFFFFFFu;
    for(size_t i=0;i<n;i++){ c^=p[i]; for(int k=0;k<8;k++) c=(c>>1)^(0xEDB88320u&(0u-(c&1u))); }
    return ~c;
}
inline void Seal(ParamsBlob& b){ b.magic=kMagic; b.version=kVersion; b.crc=Crc32(&b,offsetof(ParamsBlob,crc)); }
inline bool Validate(const ParamsBlob& b){
    if(b.magic!=kMagic||b.version!=kVersion) return false;
    if(b.crc!=Crc32(&b,offsetof(ParamsBlob,crc))) return false;
    for(int i=0;i<kBands;i++) if(!std::isfinite(b.eqDb[i])||b.eqDb[i]<-12.001f||b.eqDb[i]>12.001f) return false;
    if(!std::isfinite(b.levelerAmount)||!std::isfinite(b.surroundAmount)) return false;
    return true;
}
inline void ApplyTo(const ParamsBlob& b, Chain& c){
    for(int i=0;i<kBands;i++) c.eq.SetGain(i,b.eqDb[i]);
    c.eq.SetEnabled(b.flags&kFlagEq);
    c.lev.SetAmount(b.levelerAmount); c.lev.SetEnabled(b.flags&kFlagLeveler);
    c.sur.SetAmount(b.surroundAmount); c.sur.SetEnabled(b.flags&kFlagSurround);
    c.SetFullProtection(b.flags&kFlagFullProtection);
}

// Lock-free single-writer/single-reader handoff: the audio thread never blocks or waits.
class SharedParams {
public:
    void Write(const ParamsBlob& v){
        uint32_t s=seq_.load(std::memory_order_relaxed);
        seq_.store(s+1,std::memory_order_release);            // odd = write in progress
        std::atomic_thread_fence(std::memory_order_release);
        std::memcpy(&data_,&v,sizeof v);
        std::atomic_thread_fence(std::memory_order_release);
        seq_.store(s+2,std::memory_order_release);
    }
    // true only when a NEW consistent snapshot was copied into out
    bool TryRead(ParamsBlob& out, uint32_t& lastSeen) const {
        uint32_t s1=seq_.load(std::memory_order_acquire);
        if((s1&1u)||s1==lastSeen||s1==0) return false;
        std::atomic_thread_fence(std::memory_order_acquire);
        ParamsBlob tmp; std::memcpy(&tmp,&data_,sizeof tmp);
        std::atomic_thread_fence(std::memory_order_acquire);
        if(seq_.load(std::memory_order_acquire)!=s1) return false;
        out=tmp; lastSeen=s1; return true;
    }
private:
    std::atomic<uint32_t> seq_{0}; ParamsBlob data_{};
};
} // namespace harmoni
