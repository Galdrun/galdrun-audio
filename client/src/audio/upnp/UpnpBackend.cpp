#include "audio/upnp/UpnpBackend.h"

#include "discovery/NodeId.h"
#include "util/Logger.h"
#include "util/Time.h"

#include <algorithm>
#include <chrono>
#include <cstdio>
#include <cstring>

namespace multiroom {
namespace {

constexpr uint64_t kNsPerMs = 1000000ULL;
constexpr uint64_t kNsPerSecond = 1000000000ULL;
constexpr uint32_t kRate = 44100;
constexpr uint32_t kChannels = 2;
constexpr uint32_t kFrameBytes = kChannels * 2;
constexpr uint32_t kPeriodFrames = 882;    // 20 ms
constexpr uint32_t kLeadFrames = 3 * kPeriodFrames;
constexpr uint32_t kMaxQueuedFrames = kRate; // while the renderer starts, or does not take it
constexpr uint64_t kSuspendedNs = 2 * kNsPerSecond;
constexpr int kActionTimeoutMs = 3000;
constexpr int kLastActionTimeoutMs = 1000; // stop() waits for it

AudioFormat streamFormat()
{
    AudioFormat format;
    format.sampleRate = kRate;
    format.channels = kChannels;
    format.sampleType = AudioFormat::SampleType::Int16;
    return format;
}

void put(std::string& out, uint32_t value, int bytes)
{
    for (int i = 0; i < bytes; ++i)
        out += static_cast<char>((value >> (8 * i)) & 0xFF);
}

std::string wavHeader(uint32_t dataBytes)
{
    std::string out = "RIFF";
    put(out, dataBytes + 36, 4);
    out += "WAVEfmt ";
    put(out, 16, 4);
    put(out, 1, 2); // PCM
    put(out, kChannels, 2);
    put(out, kRate, 4);
    put(out, kRate * kFrameBytes, 4);
    put(out, kFrameBytes, 2);
    put(out, 16, 2);
    out += "data";
    put(out, dataBytes, 4);
    return out;
}

void fade(std::vector<int16_t>& block, bool in)
{
    const size_t frames = block.size() / kChannels;
    for (size_t i = 0; i < frames; ++i)
    {
        const double gain =
            static_cast<double>(in ? i : frames - 1 - i) / static_cast<double>(frames);
        for (size_t c = 0; c < kChannels; ++c)
            block[i * kChannels + c] =
                static_cast<int16_t>(static_cast<double>(block[i * kChannels + c]) * gain);
    }
}

// The same 20 ms in one frame more or less: a pitch change of 0.1 percent,
// with no step at either end.
std::vector<int16_t> stretched(const std::vector<int16_t>& in, size_t frames)
{
    const size_t have = in.size() / kChannels;
    std::vector<int16_t> out(frames * kChannels);
    for (size_t i = 0; i < frames; ++i)
    {
        const double at = static_cast<double>(i) * static_cast<double>(have - 1) /
                          static_cast<double>(frames - 1);
        const size_t left = std::min(static_cast<size_t>(at), have - 2);
        const double part = at - static_cast<double>(left);
        for (size_t c = 0; c < kChannels; ++c)
        {
            const double a = in[left * kChannels + c];
            const double b = in[(left + 1) * kChannels + c];
            const double value = a + (b - a) * part;
            out[i * kChannels + c] = static_cast<int16_t>(value < 0 ? value - 0.5 : value + 0.5);
        }
    }
    return out;
}

// "H+:MM:SS[.F]" in seconds.
bool parsePosition(const std::string& text, double& out)
{
    unsigned hours = 0;
    unsigned minutes = 0;
    unsigned seconds = 0;
    if (text.size() > 20 || std::sscanf(text.c_str(), "%u:%u:%u", &hours, &minutes, &seconds) != 3 ||
        hours > 1000 || minutes > 59 || seconds > 59)
        return false;
    out = hours * 3600.0 + minutes * 60.0 + seconds;
    return true;
}

} // namespace

UpnpBackend::UpnpBackend(std::string renderer) : UpnpBackend(std::move(renderer), Timing()) {}

UpnpBackend::UpnpBackend(std::string renderer, Timing timing)
    : setting_(std::move(renderer)), timing_(timing), renderer_(cancel_)
{
}

UpnpBackend::~UpnpBackend()
{
    close();
}

std::vector<AudioDeviceInfo> UpnpBackend::enumeratePlaybackDevices(CapabilityScan)
{
    // Known without asking: whatever the renderer lists, it gets the one
    // format that was tested, and it may be switched off right now.
    AudioDeviceInfo device;
    device.id = "upnp:" + setting_;
    device.name = "UPnP renderer";
    device.description = setting_;
    device.isDefault = true;
    device.exclusiveFormats.push_back(streamFormat());
    device.sharedFormats.push_back(streamFormat());
    return std::vector<AudioDeviceInfo>(1, device);
}

bool UpnpBackend::open(const AudioBackendConfig& config)
{
    close();
    const std::lock_guard<std::mutex> lock(mutex_);
    if (!library_.isReady())
    {
        lastError_ = library_.error();
        return false;
    }
    if (config.renderCallback == nullptr || !(config.format == streamFormat()))
    {
        lastError_ = "a UPnP renderer is played 44100 Hz, 16 bit, stereo only";
        return false;
    }
    config_ = config;
    lastError_.clear();
    pulledFrames_ = 0;
    underruns_ = 0;
    startedNs_ = 0;
    state_ = BackendState::Open;
    return true;
}

bool UpnpBackend::start()
{
    {
        const std::lock_guard<std::mutex> lock(mutex_);
        if (state_ == BackendState::Running)
            return true;
        if (state_ != BackendState::Open)
        {
            lastError_ = "the renderer is not open";
            return false;
        }
        stopping_ = false;
        cancel_ = false;
        phase_ = Phase::Idle;
        wanted_ = false;
        silentFrames_ = 0;
        queue_.clear();
        queuedFrames_ = 0;
        cutFrames_ = 0;
        trimFrames_ = 0;
        fadeIn_ = false;
        connected_ = false;
        endStream_ = false;
        pulledFrames_ = 0;
        startedNs_ = monotonicNowNs();
        state_ = BackendState::Running;
    }
    controlThread_ = std::thread([this] { controlLoop(); });
    serveThread_ = std::thread([this] { serveLoop(); });
    renderThread_ = std::thread([this] { renderLoop(); });
    return true;
}

void UpnpBackend::stop()
{
    {
        const std::lock_guard<std::mutex> lock(mutex_);
        stopping_ = true;
        cancel_ = true;
    }
    changed_.notify_all();
    if (renderThread_.joinable())
        renderThread_.join();
    if (controlThread_.joinable())
        controlThread_.join(); // tells the renderer to stop
    if (serveThread_.joinable())
        serveThread_.join();
    const std::lock_guard<std::mutex> lock(mutex_);
    if (state_ == BackendState::Running)
        state_ = BackendState::Open;
}

void UpnpBackend::close()
{
    stop();
    const std::lock_guard<std::mutex> lock(mutex_);
    state_ = BackendState::Closed;
}

BackendState UpnpBackend::state() const
{
    const std::lock_guard<std::mutex> lock(mutex_);
    return state_;
}

AudioFormat UpnpBackend::currentFormat() const
{
    const std::lock_guard<std::mutex> lock(mutex_);
    return state_ == BackendState::Closed ? AudioFormat() : config_.format;
}

uint32_t UpnpBackend::bufferFrames() const
{
    return kPeriodFrames;
}

AudioClockSnapshot UpnpBackend::clockSnapshot()
{
    AudioClockSnapshot out;
    const std::lock_guard<std::mutex> lock(mutex_);
    if (state_ != BackendState::Running || pulledFrames_ == 0)
        return out;
    const uint64_t now = monotonicNowNs();
    const uint64_t elapsed = now - startedNs_;
    const uint64_t frames = elapsed / kNsPerSecond * kRate +
                            elapsed % kNsPerSecond * kRate / kNsPerSecond;
    out.deviceFramePosition = std::min(frames, pulledFrames_);
    out.monotonicTimeNs = now;
    out.nominalSampleRate = kRate;
    out.quality = AudioClockQuality::Estimated;
    return out;
}

uint64_t UpnpBackend::underrunCount() const
{
    const std::lock_guard<std::mutex> lock(mutex_);
    return underruns_;
}

std::string UpnpBackend::lastError() const
{
    const std::lock_guard<std::mutex> lock(mutex_);
    return lastError_;
}

void UpnpBackend::fail(const std::string& reason)
{
    MULTIROOM_WARN("UPnP: %s", reason.c_str());
    {
        const std::lock_guard<std::mutex> lock(mutex_);
        if (state_ != BackendState::Running)
            return;
        lastError_ = reason;
        state_ = BackendState::Failed;
    }
    changed_.notify_all();
}

// ---------------------------------------------------------------------------
// The room's audio, by this machine's clock.

void UpnpBackend::renderLoop()
{
    std::unique_lock<std::mutex> lock(mutex_);
    while (!stopping() && state_ == BackendState::Running)
    {
        const uint64_t ahead = pulledFrames_ > kLeadFrames ? pulledFrames_ - kLeadFrames : 0;
        const uint64_t due = startedNs_ + ahead / kRate * kNsPerSecond +
                             ahead % kRate * kNsPerSecond / kRate;
        const uint64_t now = monotonicNowNs();
        if (now < due)
        {
            changed_.wait_for(lock, std::chrono::nanoseconds(due - now));
            continue;
        }
        if (now - due > kSuspendedNs)
        {
            lock.unlock();
            fail("this computer was suspended; the stream starts again");
            return;
        }

        const AudioBackendConfig config = config_;
        lock.unlock();
        Block block(kPeriodFrames * kChannels, 0);
        const uint32_t filled =
            std::min(config.renderCallback(config.userData, block.data(), kPeriodFrames),
                     kPeriodFrames);
        std::fill(block.begin() + static_cast<std::ptrdiff_t>(filled * kChannels), block.end(),
                  static_cast<int16_t>(0));
        lock.lock();
        if (filled < kPeriodFrames)
            ++underruns_;
        pulledFrames_ += kPeriodFrames;
        queueBlock(std::move(block));
    }
}

void UpnpBackend::queueBlock(Block block)
{
    const bool silent =
        std::all_of(block.begin(), block.end(), [](int16_t sample) { return sample == 0; });
    if (!silent)
    {
        // A renderer somebody else took is taken back only by a new beginning.
        if (phase_ == Phase::Yielded && silentFrames_ >= kRate)
            phase_ = Phase::Idle;
        if (phase_ == Phase::Idle && !wanted_)
        {
            wanted_ = true;
            changed_.notify_all();
        }
        silentFrames_ = 0;
    }
    else
        silentFrames_ += kPeriodFrames;

    if (phase_ != Phase::Playing && !wanted_)
        return;

    correct(block, silent);
    if (block.empty())
        return;
    queuedFrames_ += block.size() / kChannels;
    queue_.push_back(std::move(block));
    // The newest second is kept: older audio would only add to the delay.
    while (queuedFrames_ > kMaxQueuedFrames)
    {
        queuedFrames_ -= queue_.front().size() / kChannels;
        queue_.pop_front();
    }
}

void UpnpBackend::correct(Block& block, bool silent)
{
    const int64_t frames = static_cast<int64_t>(block.size() / kChannels);
    if (cutFrames_ > 0)
    {
        if (!fadeIn_)
        {
            fadeIn_ = true; // the last block before the cut
            fade(block, false);
            return;
        }
        cutFrames_ -= frames;
        block.clear();
        return;
    }
    if (fadeIn_)
    {
        fadeIn_ = false;
        fade(block, true);
    }
    if (trimFrames_ == 0)
        return;
    if (silent && trimFrames_ >= frames)
    {
        trimFrames_ -= frames;
        block.clear();
    }
    else if (silent && trimFrames_ <= -frames)
    {
        trimFrames_ += frames;
        block.resize(block.size() * 2, 0);
    }
    else
    {
        const int64_t one = trimFrames_ > 0 ? 1 : -1;
        trimFrames_ -= one;
        block = stretched(block, static_cast<size_t>(frames - one));
    }
}

// ---------------------------------------------------------------------------
// The stream the renderer fetches.

bool UpnpBackend::openListener(const std::string& address, std::string& error)
{
    const net::Socket socket = ::socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    sockaddr_in local;
    std::memset(&local, 0, sizeof(local));
    local.sin_family = AF_INET;
    ::inet_pton(AF_INET, address.c_str(), &local.sin_addr);
    socklen_t size = static_cast<socklen_t>(sizeof(local));
    if (socket == net::kInvalidSocket || !net::setNonBlocking(socket) ||
        ::bind(socket, reinterpret_cast<const sockaddr*>(&local), sizeof(local)) != 0 ||
        ::listen(socket, 4) != 0 ||
        ::getsockname(socket, reinterpret_cast<sockaddr*>(&local), &size) != 0)
    {
        error = "cannot offer the stream on " + address + ": " + net::errorMessage(net::lastError());
        net::closeSocket(socket);
        return false;
    }
    const std::lock_guard<std::mutex> lock(mutex_);
    net::closeSocket(listener_);
    listener_ = socket;
    endStream_ = true; // one that is still open would take the new one's audio
    rendererHost_ = renderer_.host();
    // Nobody else on the network can guess it.
    streamPath_ = "/" + discovery::generateRandomId() + discovery::generateRandomId() + ".wav";
    streamUrl_ = "http://" + address + ":" + std::to_string(ntohs(local.sin_port)) + streamPath_;
    return true;
}

void UpnpBackend::serveLoop()
{
    while (true)
    {
        {
            std::unique_lock<std::mutex> lock(mutex_);
            changed_.wait_for(lock, std::chrono::milliseconds(10));
            if (stopping() || state_ != BackendState::Running)
                break;
            if (endStream_)
            {
                endStream_ = false;
                lock.unlock();
                dropConnection();
            }
        }
        acceptOne();
        sendSome();
    }
    dropConnection();
    const std::lock_guard<std::mutex> lock(mutex_);
    net::closeSocket(listener_);
    listener_ = net::kInvalidSocket;
}

void UpnpBackend::dropConnection()
{
    net::closeSocket(connection_);
    connection_ = net::kInvalidSocket;
    outgoing_.clear();
    outgoingSent_ = 0;
    const std::lock_guard<std::mutex> lock(mutex_);
    connected_ = false;
}

void UpnpBackend::acceptOne()
{
    std::string host;
    std::string path;
    net::Socket socket = net::kInvalidSocket;
    sockaddr_in from;
    std::memset(&from, 0, sizeof(from));
    {
        const std::lock_guard<std::mutex> lock(mutex_);
        if (listener_ == net::kInvalidSocket)
            return;
        socklen_t size = static_cast<socklen_t>(sizeof(from));
        socket = ::accept(listener_, reinterpret_cast<sockaddr*>(&from), &size);
        host = rendererHost_;
        path = streamPath_;
    }
    if (socket == net::kInvalidSocket)
        return;
    char sender[INET_ADDRSTRLEN] = {};
    if (::inet_ntop(AF_INET, &from.sin_addr, sender, sizeof(sender)) == nullptr || host != sender ||
        !net::setNonBlocking(socket))
    {
        MULTIROOM_WARN("UPnP: refused %s, which is not the renderer", sender);
        net::closeSocket(socket);
        return;
    }

    // Short, and only ever for the renderer itself.
    std::string request;
    const uint64_t deadline = monotonicNowNs() + 500 * kNsPerMs;
    while (request.find("\r\n\r\n") == std::string::npos && request.size() < 8192 &&
           monotonicNowNs() < deadline && !stopping())
    {
        char buffer[2048];
        const int count = net::receive(socket, buffer, static_cast<int>(sizeof(buffer)));
        if (count > 0)
            request.append(buffer, static_cast<size_t>(count));
        else if (count == 0 || !net::wouldBlock(net::lastError()))
            break;
        else
            std::this_thread::sleep_for(std::chrono::milliseconds(2));
    }

    const bool head = request.compare(0, 5, "HEAD ") == 0;
    const bool get = request.compare(0, 4, "GET ") == 0;
    const size_t at = head ? 5 : 4;
    const bool known = (head || get) && request.compare(at, path.size(), path) == 0 &&
                       request.size() > at + path.size() && request[at + path.size()] == ' ';
    std::string answer;
    if (!known)
        answer = "HTTP/1.1 404 Not Found\r\nContent-Length: 0\r\nConnection: close\r\n\r\n";
    else
        answer = "HTTP/1.1 200 OK\r\nContent-Type: audio/wav\r\nContent-Length: " +
                 std::to_string(timing_.streamBytes + 44) +
                 "\r\nAccept-Ranges: none\r\nConnection: close\r\n"
                 "transferMode.dlna.org: Streaming\r\n"
                 "contentFeatures.dlna.org: DLNA.ORG_OP=00;DLNA.ORG_CI=0;"
                 "DLNA.ORG_FLAGS=01700000000000000000000000000000\r\n\r\n";
    if (!known || head)
    {
        net::transmit(socket, answer.data(), static_cast<int>(answer.size()));
        net::closeSocket(socket);
        return;
    }

    // The newest request is the one that plays: some devices look first.
    dropConnection();
    connection_ = socket;
    const int one = 1;
    ::setsockopt(socket, IPPROTO_TCP, TCP_NODELAY, reinterpret_cast<const char*>(&one),
                 sizeof(one));
    // What waits in here is delay nobody can take back.
    const int sendBuffer = 32 * 1024;
    ::setsockopt(socket, SOL_SOCKET, SO_SNDBUF, reinterpret_cast<const char*>(&sendBuffer),
                 sizeof(sendBuffer));
    outgoing_ = answer + wavHeader(static_cast<uint32_t>(timing_.streamBytes));
    headerLeft_ = outgoing_.size();
    const std::lock_guard<std::mutex> lock(mutex_);
    connected_ = true;
    sentBytes_ = 0;
}

void UpnpBackend::sendSome()
{
    if (connection_ == net::kInvalidSocket)
        return;
    for (;;)
    {
        if (outgoingSent_ == outgoing_.size())
        {
            outgoing_.clear();
            outgoingSent_ = 0;
            const std::lock_guard<std::mutex> lock(mutex_);
            while (!queue_.empty())
            {
                // Little-endian on every platform this backend is built for.
                const Block& block = queue_.front();
                outgoing_.append(reinterpret_cast<const char*>(block.data()), block.size() * 2);
                queuedFrames_ -= block.size() / kChannels;
                queue_.pop_front();
            }
            if (outgoing_.empty())
                break;
        }
        const int count = net::transmit(connection_, outgoing_.data() + outgoingSent_,
                                        static_cast<int>(outgoing_.size() - outgoingSent_));
        if (count > 0)
        {
            outgoingSent_ += static_cast<size_t>(count);
            const size_t header = std::min(headerLeft_, static_cast<size_t>(count));
            headerLeft_ -= header;
            const std::lock_guard<std::mutex> lock(mutex_);
            sentBytes_ += static_cast<size_t>(count) - header;
            continue;
        }
        if (count < 0 && net::wouldBlock(net::lastError()))
            break;
        dropConnection();
        return;
    }
    // Notices a renderer that hung up while nothing is being sent.
    char ignored[256];
    const int count = net::receive(connection_, ignored, static_cast<int>(sizeof(ignored)));
    if (count == 0 || (count < 0 && !net::wouldBlock(net::lastError())))
        dropConnection();
}

// ---------------------------------------------------------------------------
// The renderer itself.

void UpnpBackend::controlLoop()
{
    // Looked up before it is needed, so the first song does not wait for it.
    // A renderer that is off is only a failure once there is sound for it.
    std::string ignored;
    if (!renderer_.isFound() && !renderer_.find(setting_, ignored) && !stopping())
        MULTIROOM_INFO("UPnP: %s", ignored.c_str());

    while (true)
    {
        Phase phase = Phase::Idle;
        bool wanted = false;
        bool idle = false;
        {
            std::unique_lock<std::mutex> lock(mutex_);
            if (!stopping() && !wanted_)
                changed_.wait_for(lock, std::chrono::milliseconds(50));
            if (stopping() || state_ != BackendState::Running)
                break;
            phase = phase_;
            wanted = wanted_;
            idle = silentFrames_ >= static_cast<uint64_t>(timing_.idleStopMs) * kRate / 1000;
        }

        if (wanted)
        {
            std::string error;
            if (!play(error))
            {
                if (!stopping())
                    fail(error);
                break;
            }
            continue;
        }
        if (phase != Phase::Playing)
            continue;
        if (idle)
        {
            MULTIROOM_INFO("UPnP: silent; letting \"%s\" go", renderer_.name().c_str());
            letGo(kActionTimeoutMs);
            continue;
        }
        if (monotonicNowNs() >= nextWatchNs_)
            watch();
    }

    // A renderer that stopped answering is not waited for.
    cancel_ = false;
    bool ours = false;
    {
        const std::lock_guard<std::mutex> lock(mutex_);
        ours = phase_ == Phase::Playing && state_ == BackendState::Running;
    }
    if (ours && !wasLost_)
        letGo(kLastActionTimeoutMs);
}

bool UpnpBackend::play(std::string& error)
{
    std::string answer;
    // Twice, because the address of the first try may be from before the
    // renderer was restarted.
    for (int attempt = 0; attempt < 2; ++attempt)
    {
        if (stopping())
            return false;
        const bool fresh = !renderer_.isFound();
        if (fresh && !renderer_.find(setting_, error))
            return false;
        if (!openListener(renderer_.localAddress(), error))
            return false;

        const std::string title = "<dc:title>" MULTIROOM_BRAND_NAME "</dc:title>";
        const std::string metadata =
            "<DIDL-Lite xmlns=\"urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/\" "
            "xmlns:dc=\"http://purl.org/dc/elements/1.1/\" "
            "xmlns:upnp=\"urn:schemas-upnp-org:metadata-1-0/upnp/\">"
            "<item id=\"0\" parentID=\"-1\" restricted=\"1\">" + title +
            "<upnp:class>object.item.audioItem.musicTrack</upnp:class>"
            "<res protocolInfo=\"http-get:*:audio/wav:*\">" + streamUrl_ + "</res></item></DIDL-Lite>";
        {
            // From here on this is the renderer's to fetch, and stop()'s to end.
            const std::lock_guard<std::mutex> lock(mutex_);
            phase_ = Phase::Playing;
            wanted_ = false;
        }
        bool unreachable = false;
        const bool playing =
            renderer_.action("SetAVTransportURI",
                             {{"CurrentURI", streamUrl_}, {"CurrentURIMetaData", metadata}},
                             kActionTimeoutMs, answer, error, &unreachable) &&
            renderer_.action("Play", {{"Speed", "1"}}, kActionTimeoutMs, answer, error, &unreachable);
        if (playing)
        {
            MULTIROOM_INFO("UPnP: \"%s\" plays this room", renderer_.name().c_str());
            const uint64_t now = monotonicNowNs();
            playedNs_ = answeredNs_ = connectedNs_ = now;
            nextWatchNs_ = now + 250 * kNsPerMs;
            heardPlaying_ = sawOurs_ = wasLost_ = false;
            othersSeen_ = stoppedSeen_ = 0;
            lastPosition_ = lastSent_ = 0.0;
            reserve_.reset();
            return true;
        }
        renderer_.forget();
        if (!unreachable || fresh)
            return false;
    }
    return false;
}

void UpnpBackend::watch()
{
    // Not a whole number of seconds: the position is, and samples always taken
    // at the same phase of it would never show the true reserve.
    nextWatchNs_ = monotonicNowNs() + (reserve_.starting() ? 270 : 1070) * kNsPerMs;

    std::string transport;
    std::string position;
    std::string error;
    const auto sent = [this](bool& connected) {
        const std::lock_guard<std::mutex> lock(mutex_);
        connected = connected_;
        return static_cast<double>(sentBytes_) / (kRate * kFrameBytes);
    };
    bool connected = false;
    const bool answered =
        renderer_.action("GetTransportInfo", {}, kActionTimeoutMs, transport, error);
    const double sentBefore = sent(connected);
    if (!answered ||
        !renderer_.action("GetPositionInfo", {}, kActionTimeoutMs, position, error))
    {
        if (stopping())
            return;
        if (!wasLost_)
            MULTIROOM_WARN("UPnP: %s", error.c_str());
        wasLost_ = true;
        if (monotonicNowNs() - answeredNs_ > timing_.lostMs * kNsPerMs)
        {
            renderer_.forget();
            fail("the renderer no longer answers");
        }
        return;
    }
    const double sentAfter = sent(connected);
    const uint64_t now = monotonicNowNs();
    answeredNs_ = now;
    // Progress, not an open socket: a cut cable leaves one open for minutes.
    if (connected && sentAfter != lastSent_)
        connectedNs_ = now;
    lastSent_ = sentAfter;

    std::string state;
    std::string uri;
    upnp::xmlText(transport, "CurrentTransportState", state);
    upnp::xmlText(position, "TrackURI", uri);

    // Somebody chose something else on the renderer: theirs now. Not before
    // ours was seen, because some devices show the old one for a moment, and
    // twice, because that moment may come again.
    const bool ours = uri.find(streamPath_) != std::string::npos;
    sawOurs_ = sawOurs_ || ours;
    othersSeen_ = sawOurs_ && !ours && !uri.empty() ? othersSeen_ + 1 : 0;
    if (othersSeen_ >= 2)
    {
        yield("plays something else now");
        return;
    }

    if (state == "PLAYING")
    {
        heardPlaying_ = true;
        stoppedSeen_ = 0;
        wasLost_ = false;
    }
    else if (heardPlaying_ && !wasLost_ && (state == "STOPPED" || state == "PAUSED_PLAYBACK"))
    {
        // Stopped at the device or in its own app: not started again behind
        // the back of whoever did it.
        if (++stoppedSeen_ >= 2)
        {
            yield("was stopped by somebody");
            return;
        }
    }
    else if (!heardPlaying_ && now - playedNs_ > timing_.startMs * kNsPerMs)
    {
        renderer_.forget();
        fail("the renderer does not start playing (" + state.substr(0, 40) + ")");
        return;
    }
    if (state != "PLAYING" && (heardPlaying_ || wasLost_) &&
        now - connectedNs_ > timing_.restartMs * kNsPerMs)
    {
        MULTIROOM_INFO("UPnP: \"%s\" lost the stream; starting it again", renderer_.name().c_str());
        const std::lock_guard<std::mutex> lock(mutex_);
        queue_.clear();
        queuedFrames_ = 0;
        cutFrames_ = trimFrames_ = 0;
        wanted_ = true;
        return;
    }

    // The WAV header names a length, and the renderer stops there. In a
    // silence during its last tenth, or at the last moment without one.
    const double length = static_cast<double>(timing_.streamBytes) / (kRate * kFrameBytes);
    bool silent = false;
    bool correcting = false;
    {
        const std::lock_guard<std::mutex> lock(mutex_);
        silent = silentFrames_ >= kRate;
        correcting = cutFrames_ > 0 || trimFrames_ != 0;
    }
    if (sentAfter > length - 5.0 || (silent && sentAfter > length * 0.9))
    {
        MULTIROOM_INFO("UPnP: the stream reached its length; starting the next one");
        const std::lock_guard<std::mutex> lock(mutex_);
        wanted_ = true;
        return;
    }

    std::string text;
    double played = 0.0;
    if (state != "PLAYING" || !connected || !upnp::xmlText(position, "RelTime", text) ||
        !parsePosition(text, played) || played < 1.0)
        return;
    if (played < lastPosition_)
        reserve_.reset();
    lastPosition_ = played;
    const bool knownBefore = reserve_.known();
    const ReserveKeeper::Correction correction =
        reserve_.add((sentBefore + sentAfter) / 2 - played, correcting);
    if (!knownBefore && reserve_.known())
        MULTIROOM_INFO("UPnP: \"%s\" plays %.1f s behind this room's stream",
                       renderer_.name().c_str(), reserve_.reserve());
    if (correction.seconds != 0.0)
    {
        MULTIROOM_INFO("UPnP: %s %.2f s%s", correction.seconds > 0 ? "leaving out" : "adding",
                       correction.seconds > 0 ? correction.seconds : -correction.seconds,
                       correction.atOnce ? " after a slow start" : " to keep the delay");
        const std::lock_guard<std::mutex> lock(mutex_);
        const int64_t frames = static_cast<int64_t>(correction.seconds * kRate);
        if (correction.atOnce)
            cutFrames_ = frames;
        else
            trimFrames_ = frames;
    }
}

void UpnpBackend::yield(const char* why)
{
    MULTIROOM_INFO("UPnP: \"%s\" %s; this room stays silent until it is started again",
                   renderer_.name().c_str(), why);
    {
        const std::lock_guard<std::mutex> lock(mutex_);
        phase_ = Phase::Yielded;
        silentFrames_ = 0;
        queue_.clear();
        queuedFrames_ = 0;
        cutFrames_ = trimFrames_ = 0;
        fadeIn_ = false;
        endStream_ = true;
        net::closeSocket(listener_);
        listener_ = net::kInvalidSocket;
    }
    changed_.notify_all();
}

void UpnpBackend::letGo(int timeoutMs)
{
    // Only what is still ours is stopped.
    std::string answer;
    std::string error;
    std::string uri;
    if (renderer_.action("GetPositionInfo", {}, timeoutMs, answer, error) &&
        upnp::xmlText(answer, "TrackURI", uri) &&
        (uri.empty() || uri.find(streamPath_) != std::string::npos) &&
        !renderer_.action("Stop", {}, timeoutMs, answer, error))
        MULTIROOM_WARN("UPnP: %s", error.c_str());

    const std::lock_guard<std::mutex> lock(mutex_);
    phase_ = Phase::Idle;
    queue_.clear();
    queuedFrames_ = 0;
    cutFrames_ = trimFrames_ = 0;
    fadeIn_ = false;
    endStream_ = true;
    net::closeSocket(listener_);
    listener_ = net::kInvalidSocket;
}

} // namespace multiroom
