#pragma once

#include <algorithm>
#include <cmath>
#include <cstdint>

namespace multiroom {

// Keeps the audio a UPnP renderer holds -- which is the room's delay -- from
// growing or running dry: the renderer plays at its own sound card's speed and
// nobody measures that. Fed with "seconds sent minus the position the renderer
// reports"; answers how much audio to leave out (positive) or to stretch
// (negative).
//
// The position comes in whole seconds, rounded down, so a single sample is up
// to a second too large. The smallest of many samples taken at drifting
// phases is the true reserve; that is why nothing here acts on one sample.
class ReserveKeeper
{
public:
    struct Correction
    {
        double seconds = 0.0;
        bool atOnce = false; // a slow start: cut it now instead of trimming
    };

    static constexpr int kStartSamples = 12;   // at 4 per second
    static constexpr int kSettleSamples = 12;  // ignored after a cut
    static constexpr int kWindowSamples = 60;  // about one per second
    static constexpr double kCutAbove = 2.2;   // seconds
    static constexpr double kCutTo = 1.5;
    static constexpr double kDeadband = 0.1;
    static constexpr double kStall = 0.3;      // drift never moves this much in one window
    static constexpr double kMostKept = 2.5;

    void reset() { *this = ReserveKeeper(); }

    // The first seconds decide whether the start left too much behind.
    bool starting() const { return !started_; }
    bool known() const { return hasTarget_; }
    double reserve() const { return last_; }

    // `correcting` while an earlier correction is still being worked off: the
    // samples taken meanwhile belong to neither side of it.
    Correction add(double lagSeconds, bool correcting)
    {
        Correction out;
        if (correcting)
        {
            clearWindow();
            return out;
        }
        if (settle_ > 0)
        {
            --settle_;
            return out;
        }
        smallest_ = count_ == 0 ? lagSeconds : std::min(smallest_, lagSeconds);
        if (++count_ < (started_ ? kWindowSamples : kStartSamples))
            return out;

        last_ = smallest_;
        clearWindow();
        if (!started_)
        {
            if (last_ > kCutAbove)
            {
                out.seconds = last_ - kCutTo;
                out.atOnce = true;
                settle_ = kSettleSamples;
                return out;
            }
            started_ = true;
            return out;
        }
        if (!hasTarget_ || last_ - target_ > kStall)
        {
            // The first full window, or a renderer that ran dry and now holds
            // more: it evidently needs it, up to a limit.
            target_ = std::min(last_, kMostKept);
            hasTarget_ = true;
        }
        const double off = last_ - target_;
        if (std::fabs(off) > kDeadband)
            out.seconds = off;
        return out;
    }

private:
    void clearWindow()
    {
        count_ = 0;
        smallest_ = 0.0;
    }

    bool started_ = false;
    bool hasTarget_ = false;
    int settle_ = 0;
    int count_ = 0;
    double smallest_ = 0.0;
    double target_ = 0.0;
    double last_ = 0.0;
};

} // namespace multiroom
