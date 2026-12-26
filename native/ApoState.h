// Runtime heartbeat the APO publishes (named shared memory, read-only for everyone) so the app can show
// what Windows is really doing with the processor. 16 x 32-bit values = 64 bytes. Layout mirrored in ApoProbe.cs.
#pragma once
#include <windows.h>
#define HARMONI_STATE_NAME  L"Global\\HarmoniApoState"
#define HARMONI_STATE_MAGIC 0x53504148   // 'HAPS'

struct ApoState {
    volatile LONG magic;          //  0
    volatile LONG version;        //  4
    volatile LONG instances;      //  8  live APO objects
    volatile LONG activeLocks;    // 12  currently locked for processing
    volatile LONG totalLocks;     // 16  LockForProcess successes since load
    volatile LONG lockFailures;   // 20
    volatile LONG formatRejects;  // 24  formats the APO refused
    volatile LONG processBlocks;  // 28  APOProcess calls with real audio
    volatile LONG paramsApplied;  // 32  settings snapshots applied
    volatile LONG paramsSeq;      // 36  sequence number of the last applied snapshot
    volatile LONG paramsFlags;    // 40  flags of the last applied snapshot (1 EQ, 2 leveler, 4 surround, 8 full protection)
    volatile LONG paramsError;    // 44  0 = settings file readable; Win32 error, or 0xFFFF0001 (bad content) / 0xFFFF0002 (bad size)
    volatile LONG sampleRate;     // 48
    volatile LONG channels;       // 52
    volatile LONG pid;            // 56
    volatile LONG reserved;       // 60
};
static_assert(sizeof(ApoState) == 64, "ApoState must be 64 bytes");
