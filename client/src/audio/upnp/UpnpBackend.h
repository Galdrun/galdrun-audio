#pragma once

// A UPnP media renderer as this client's sound card. Created only through
// createPlatformAudioBackend() in audio/AudioBackend.h.
//
// The renderer fetches one endless WAV stream over HTTP from this process and
// is told to play it by AVTransport. What that means for the contract:
//
//  * Pace. Nothing pulls: the render thread asks for audio by this machine's
//    monotonic clock, a period at a time, and clockSnapshot() reports that
//    clock, as Estimated. It is where the room is fed, not what is heard: the
//    renderer plays its reserve (about 1 to 2 s) later, so such a room is not
//    in sync with others.
//  * Drift. The renderer's own clock differs from ours. ReserveKeeper watches
//    how much it holds and single frames are left out or added.
//  * Use. The renderer is taken when something other than silence is to be
//    played, and let go after half a minute of silence. When somebody plays
//    something else on it, it is left alone until this room begins anew.
//  * Volume. Always on the samples; the renderer's own volume is not touched.

#include "audio/IAudioBackend.h"
#include "audio/upnp/ReserveKeeper.h"
#include "audio/upnp/UpnpRenderer.h"
#include "net/Socket.h"

#include <atomic>
#include <condition_variable>
#include <cstdint>
#include <deque>
#include <memory>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

namespace multiroom {

class UpnpBackend final : public IAudioBackend
{
public:
    struct Timing
    {
        uint32_t idleStopMs = 30000;  // silence after which the renderer is let go
        uint32_t startMs = 15000;     // to begin playing
        uint32_t lostMs = 15000;      // without an answer
        uint32_t restartMs = 3000;    // without fetching the stream
        uint64_t streamBytes = 0x7FFFFF00; // 3.4 h; more than 31 bits is untested on devices
    };

    // `renderer`: "uuid:..." or the http:// address of its description.
    explicit UpnpBackend(std::string renderer);
    UpnpBackend(std::string renderer, Timing timing);
    ~UpnpBackend() override;

    std::vector<AudioDeviceInfo> enumeratePlaybackDevices(CapabilityScan scan) override;
    bool open(const AudioBackendConfig& config) override;
    bool start() override;
    void stop() override;
    void close() override;
    BackendState state() const override;
    AudioFormat currentFormat() const override;
    uint32_t bufferFrames() const override;
    AudioClockSnapshot clockSnapshot() override;
    uint64_t underrunCount() const override;
    std::string lastError() const override;

private:
    enum class Phase
    {
        Idle,    // the renderer is not ours
        Playing, // told to play our stream
        Yielded  // somebody else took it
    };

    using Block = std::vector<int16_t>;

    void renderLoop();
    void queueBlock(Block block); // mutex_ held
    void correct(Block& block, bool silent); // mutex_ held

    void serveLoop();
    bool openListener(const std::string& address, std::string& error);
    void acceptOne();
    void sendSome();
    void dropConnection();

    void controlLoop();
    bool play(std::string& error);
    void watch();
    void yield(const char* why);
    void letGo(int timeoutMs);
    void fail(const std::string& reason);
    bool stopping() const { return stopping_.load(); }

    const std::string setting_;
    const Timing timing_;
    net::Library library_;

    mutable std::mutex mutex_;
    std::condition_variable changed_;
    BackendState state_ = BackendState::Closed; // below: guarded by mutex_
    std::string lastError_;
    AudioBackendConfig config_;
    uint64_t startedNs_ = 0;
    uint64_t pulledFrames_ = 0;
    uint64_t underruns_ = 0;

    Phase phase_ = Phase::Idle;
    bool wanted_ = false; // sound is waiting for the renderer
    uint64_t silentFrames_ = 0;
    std::deque<Block> queue_;
    size_t queuedFrames_ = 0;
    int64_t cutFrames_ = 0;  // to leave out at once
    int64_t trimFrames_ = 0; // to leave out (or, negative, add) one by one
    bool fadeIn_ = false;

    std::string streamPath_;
    std::string rendererHost_;
    bool connected_ = false;
    uint64_t sentBytes_ = 0; // of samples, on the connection
    bool endStream_ = false; // the serve thread closes the connection

    std::atomic<bool> stopping_{false};
    std::atomic<bool> cancel_{false};

    // The serve thread's own, except while it is not running.
    net::Socket listener_ = net::kInvalidSocket; // guarded by mutex_
    net::Socket connection_ = net::kInvalidSocket;
    std::string outgoing_;
    size_t outgoingSent_ = 0;
    size_t headerLeft_ = 0;

    // The control thread's own.
    upnp::Renderer renderer_;
    ReserveKeeper reserve_;
    std::string streamUrl_;
    uint64_t playedNs_ = 0;
    uint64_t answeredNs_ = 0;
    uint64_t connectedNs_ = 0;
    uint64_t nextWatchNs_ = 0;
    bool heardPlaying_ = false;
    bool sawOurs_ = false;
    bool wasLost_ = false;
    int othersSeen_ = 0;
    int stoppedSeen_ = 0;
    double lastPosition_ = 0.0;
    double lastSent_ = 0.0;

    std::thread renderThread_;
    std::thread serveThread_;
    std::thread controlThread_;
};

} // namespace multiroom
