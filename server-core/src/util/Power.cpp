#include "util/Power.h"

#if defined(_WIN32)
#  ifndef WIN32_LEAN_AND_MEAN
#    define WIN32_LEAN_AND_MEAN
#  endif
#  ifndef NOMINMAX
#    define NOMINMAX
#  endif
#  include <windows.h>
#  include <realtimeapiset.h>
#else
#  include <ctime>
#endif

namespace multiroom {

uint64_t systemSuspendedNs()
{
#if defined(_WIN32)
    // The tick count goes on through a sleep and the unbiased interrupt time
    // does not; both count from boot.
    ULONGLONG unbiased = 0; // 100 ns units
    if (!QueryUnbiasedInterruptTime(&unbiased))
        return 0;
    const uint64_t withSleepNs = static_cast<uint64_t>(GetTickCount64()) * 1000000ULL;
    const uint64_t awakeNs = static_cast<uint64_t>(unbiased) * 100ULL;
    return withSleepNs > awakeNs ? withSleepNs - awakeNs : 0;
#else
    // CLOCK_BOOTTIME goes on through a suspend and CLOCK_MONOTONIC does not.
    struct timespec boot;
    struct timespec mono;
    if (clock_gettime(CLOCK_BOOTTIME, &boot) != 0 || clock_gettime(CLOCK_MONOTONIC, &mono) != 0)
        return 0;
    const uint64_t bootNs =
        static_cast<uint64_t>(boot.tv_sec) * 1000000000ULL + static_cast<uint64_t>(boot.tv_nsec);
    const uint64_t monoNs =
        static_cast<uint64_t>(mono.tv_sec) * 1000000000ULL + static_cast<uint64_t>(mono.tv_nsec);
    return bootNs > monoNs ? bootNs - monoNs : 0;
#endif
}

void keepSystemAwake(bool awake)
{
#if defined(_WIN32)
    SetThreadExecutionState(awake ? (ES_CONTINUOUS | ES_SYSTEM_REQUIRED) : ES_CONTINUOUS);
#else
    (void)awake;
#endif
}

} // namespace multiroom
