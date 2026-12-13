#pragma once

// The machine's sleep, as a zone sees it.
//
// A server on a desktop goes to standby when it is idle, and on waking its
// monotonic clock has run on through the sleep (QueryPerformanceCounter does):
// a zone that was playing finds its timeline hours ahead of every room and
// plays on by itself, through whatever the queue holds. So a zone keeps the
// machine awake while it plays, and pauses when it notices a sleep it could not
// prevent (a closed lid, a sleep asked for).
//
// Real time, not the injected IClock: a test that moves its clock by hours is
// not a machine that slept.

#include <cstdint>

namespace multiroom {

// Nanoseconds the machine has spent suspended since it booted. Only the
// difference between two readings means anything; a few milliseconds of noise
// between them are not a sleep.
uint64_t systemSuspendedNs();

// While true, the machine does not go to standby for being idle, for as long
// as the calling thread lives or until it is called again with false. Windows
// only; elsewhere nothing.
void keepSystemAwake(bool awake);

} // namespace multiroom
