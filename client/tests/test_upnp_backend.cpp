// The UPnP output against a renderer that is not there: a loopback device that
// answers SOAP, fetches the stream and plays it by the clock. No sound card, no
// multicast, no real device.

#include "TestListener.h"
#include "TestSupport.h"
#include "audio/upnp/ReserveKeeper.h"
#include "audio/upnp/UpnpBackend.h"
#include "config/ClientConfig.h"
#include "util/Time.h"

#include <algorithm>
#include <atomic>
#include <chrono>
#include <cmath>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <mutex>
#include <string>
#include <thread>
#include <vector>

using namespace multiroom;
using namespace multiroomtest;

namespace {

class FakeRenderer
{
public:
    FakeRenderer()
    {
        thread_ = std::thread([this] { serve(); });
    }
    ~FakeRenderer()
    {
        done_ = true;
        thread_.join();
        stopPlayer();
    }

    std::string url() const { return "http://" + listener_.address() + "/description.xml"; }

    std::vector<std::string> actions() const
    {
        const std::lock_guard<std::mutex> lock(mutex_);
        return actions_;
    }
    int count(const std::string& action) const
    {
        int n = 0;
        for (const std::string& a : actions())
            n += a == action ? 1 : 0;
        return n;
    }
    std::string uri() const
    {
        const std::lock_guard<std::mutex> lock(mutex_);
        return uri_;
    }
    std::string received() const
    {
        const std::lock_guard<std::mutex> lock(mutex_);
        return received_;
    }
    void takeOver()
    {
        const std::lock_guard<std::mutex> lock(mutex_);
        uri_ = "http://somebody/else.mp3";
        state_ = "PLAYING";
    }
    void setState(const std::string& state)
    {
        const std::lock_guard<std::mutex> lock(mutex_);
        state_ = state;
    }

    // Drops the stream, as a renderer that lost the network does.
    void loseStream()
    {
        dropStream_ = true;
        setState("TRANSITIONING");
    }
    std::atomic<bool> silent{false};     // answers nothing
    std::atomic<bool> refusePlay{false};
    std::atomic<int> behindSeconds{0}; // what it reports to hold on top

private:
    void serve()
    {
        while (!done_)
        {
            if (!listener_.acceptOne(20))
                continue;
            if (silent)
            {
                listener_.dropClient();
                continue;
            }
            std::string request;
            size_t head = std::string::npos;
            size_t length = 0;
            for (int i = 0; i < 20 && (head == std::string::npos || request.size() < head + 4 + length);
                 ++i)
            {
                request += listener_.receive(100);
                head = request.find("\r\n\r\n");
                const size_t at = request.find("Content-Length: ");
                if (at != std::string::npos)
                    length = static_cast<size_t>(std::atoi(request.c_str() + at + 16));
            }
            // A question that stop() broke off is nothing the renderer was told.
            if (head == std::string::npos)
            {
                listener_.dropClient();
                continue;
            }
            int status = 200;
            const std::string body = answer(request, status);
            listener_.send("HTTP/1.1 " + std::to_string(status) + " X\r\nContent-Length: " +
                           std::to_string(body.size()) + "\r\n\r\n" + body);
            listener_.dropClient();
        }
    }

    std::string answer(const std::string& request, int& status)
    {
        if (request.compare(0, 4, "GET ") == 0)
            return "<root><device><deviceType>urn:schemas-upnp-org:device:MediaRenderer:1</deviceType>"
                   "<friendlyName>Fake &amp; Co</friendlyName><UDN>uuid:fake</UDN><serviceList><service>"
                   "<serviceType>urn:schemas-upnp-org:service:AVTransport:1</serviceType>"
                   "<controlURL>/control</controlURL></service></serviceList></device></root>";
        const size_t hash = request.find('#');
        const std::string action = request.substr(hash + 1, request.find('"', hash) - hash - 1);
        std::string out;
        bool play = false;
        bool halt = false;
        {
            const std::lock_guard<std::mutex> lock(mutex_);
            if (action.compare(0, 3, "Get") != 0)
                actions_.push_back(action);
            if (action == "SetAVTransportURI")
            {
                upnp::xmlText(request, "CurrentURI", uri_);
                position_ = 0;
            }
            else if (action == "Play")
            {
                if (refusePlay)
                {
                    status = 500;
                    return "<errorDescription>no thanks</errorDescription>";
                }
                state_ = "PLAYING";
                play = true;
            }
            else if (action == "Stop")
            {
                state_ = "STOPPED";
                halt = true;
            }
            else if (action == "GetTransportInfo")
                out = "<CurrentTransportState>" + state_ + "</CurrentTransportState>";
            else if (action == "GetPositionInfo")
            {
                const int seconds = std::max(0, position_ / 176400 - behindSeconds);
                char text[16];
                std::snprintf(text, sizeof(text), "0:%02d:%02d", seconds / 60 % 60, seconds % 60);
                out = "<TrackURI>" + upnp::xmlEscape(uri_) + "</TrackURI><RelTime>" + text +
                      "</RelTime>";
            }
        }
        if (play || halt)
            stopPlayer();
        if (play)
            player_ = std::thread([this] { fetch(); });
        return "<s:Envelope><s:Body>" + out + "</s:Body></s:Envelope>";
    }

    void stopPlayer()
    {
        endPlayer_ = true;
        if (player_.joinable())
            player_.join();
        endPlayer_ = false;
    }

    void fetch()
    {
        dropStream_ = false;
        upnp::Url url;
        if (!upnp::parseUrl(uri(), url))
            return;
        const net::Socket socket = ::socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
        sockaddr_in to;
        std::memset(&to, 0, sizeof(to));
        to.sin_family = AF_INET;
        to.sin_port = htons(url.port);
        ::inet_pton(AF_INET, url.host.c_str(), &to.sin_addr);
        const std::string request = "GET " + url.path + " HTTP/1.1\r\nHost: x\r\n\r\n";
        if (::connect(socket, reinterpret_cast<const sockaddr*>(&to), sizeof(to)) == 0 &&
            net::setNonBlocking(socket))
            net::transmit(socket, request.data(), static_cast<int>(request.size()));
        {
            const std::lock_guard<std::mutex> lock(mutex_);
            received_.clear();
        }
        while (!endPlayer_ && !dropStream_)
        {
            char buffer[8192];
            const int count = net::receive(socket, buffer, static_cast<int>(sizeof(buffer)));
            if (count == 0 || (count < 0 && !net::wouldBlock(net::lastError())))
                break;
            if (count < 0)
            {
                std::this_thread::sleep_for(std::chrono::milliseconds(3));
                continue;
            }
            const std::lock_guard<std::mutex> lock(mutex_);
            received_.append(buffer, static_cast<size_t>(count));
            position_ += count;
        }
        net::closeSocket(socket);
    }

    TestListener listener_;
    mutable std::mutex mutex_;
    std::vector<std::string> actions_;
    std::string uri_;
    std::string state_ = "STOPPED";
    std::string received_;
    int position_ = 0;
    std::atomic<bool> done_{false};
    std::atomic<bool> endPlayer_{false};
    std::atomic<bool> dropStream_{false};
    std::thread thread_;
    std::thread player_;
};

// Counts up while `loud`, so a lost or doubled frame shows; zeros otherwise.
struct Source
{
    std::atomic<bool> loud{false};
    int16_t next = 1;

    static uint32_t render(void* user, void* buffer, uint32_t frames)
    {
        Source* self = static_cast<Source*>(user);
        int16_t* out = static_cast<int16_t*>(buffer);
        for (uint32_t i = 0; i < frames; ++i)
        {
            int16_t value = 0;
            if (self->loud)
            {
                value = self->next;
                self->next = self->next == 30000 ? int16_t{1} : static_cast<int16_t>(self->next + 1);
            }
            out[i * 2] = value;
            out[i * 2 + 1] = static_cast<int16_t>(-value);
        }
        return frames;
    }
};

AudioBackendConfig configFor(Source& source)
{
    AudioBackendConfig config;
    config.format.sampleRate = 44100;
    config.format.channels = 2;
    config.format.sampleType = AudioFormat::SampleType::Int16;
    config.renderCallback = &Source::render;
    config.userData = &source;
    return config;
}

UpnpBackend::Timing quick()
{
    UpnpBackend::Timing timing;
    timing.idleStopMs = 700;
    timing.startMs = 3000;
    timing.lostMs = 1200;
    timing.restartMs = 400;
    return timing;
}

std::vector<int16_t> samplesOf(const std::string& received)
{
    const size_t data = received.find("data");
    std::vector<int16_t> out;
    if (data == std::string::npos || received.size() < data + 8)
        return out;
    out.resize((received.size() - data - 8) / 2);
    std::memcpy(out.data(), received.data() + data + 8, out.size() * 2);
    return out;
}

// What a device playing `ppm` off this machine's clock would report.
double lagAt(int second, double startLag, double ppm)
{
    const double now = second * 1.07;
    const double played = now * (1.0 + ppm / 1e6) - startLag;
    return now - std::floor(played);
}

} // namespace

MULTIROOM_TEST(upnp_reserve_cuts_a_slow_start_and_then_leaves_it)
{
    ReserveKeeper keeper;
    ReserveKeeper::Correction correction;
    double lag = 5.0;
    int cuts = 0;
    for (int i = 0; i < 300; ++i)
    {
        const double now = 10.0 + i * 0.27;
        correction = keeper.add(now - std::floor(now - lag), false);
        if (correction.seconds != 0.0)
        {
            CHECK(correction.atOnce);
            CHECK_NEAR(correction.seconds, 3.5, 0.3);
            lag -= correction.seconds;
            ++cuts;
        }
    }
    CHECK_EQ(cuts, 1);
    CHECK(keeper.known());
    CHECK_NEAR(keeper.reserve(), 1.5, 0.3);
}

MULTIROOM_TEST(upnp_reserve_trims_what_was_measured_in_an_hour)
{
    // Measured on a Raumfeld room: 106 ppm slow, 0.38 s in an hour.
    ReserveKeeper keeper;
    double trimmed = 0.0;
    double largest = 0.0;
    for (int i = 0; i < 4 * 3400; ++i)
    {
        const double lag = lagAt(i, 1.5, -106.0) - trimmed;
        const ReserveKeeper::Correction correction = keeper.add(lag, false);
        CHECK(!correction.atOnce);
        CHECK(correction.seconds >= 0.0);
        trimmed += correction.seconds;
        largest = std::max(largest, correction.seconds);
    }
    CHECK_NEAR(trimmed, 4 * 3400 * 1.07 * 106e-6, 0.2);
    CHECK(largest < 0.2);
}

MULTIROOM_TEST(upnp_reserve_feeds_a_fast_renderer)
{
    ReserveKeeper keeper;
    double trimmed = 0.0;
    for (int i = 0; i < 3400; ++i)
        trimmed += keeper.add(lagAt(i, 1.5, 200.0) - trimmed, false).seconds;
    CHECK(trimmed < -0.4);
    CHECK_NEAR(trimmed, -3400 * 1.07 * 200e-6, 0.2);
}

MULTIROOM_TEST(upnp_reserve_keeps_what_a_stall_proved_necessary)
{
    ReserveKeeper keeper;
    for (int i = 0; i < 200; ++i)
        CHECK_EQ(keeper.add(lagAt(i, 1.0, 0.0), false).seconds, 0.0);
    for (int i = 200; i < 600; ++i)
        CHECK_EQ(keeper.add(lagAt(i, 1.8, 0.0), false).seconds, 0.0);
    CHECK_NEAR(keeper.reserve(), 1.8, 0.1);
}

MULTIROOM_TEST(upnp_urls_and_settings_are_checked)
{
    upnp::Url url;
    CHECK(upnp::parseUrl("http://10.0.0.5:8080/a/b.xml", url));
    CHECK_EQ(url.host, std::string("10.0.0.5"));
    CHECK_EQ(url.port, 8080);
    CHECK_EQ(url.path, std::string("/a/b.xml"));
    CHECK(upnp::parseUrl("HTTP://10.0.0.5", url));
    CHECK_EQ(url.path, std::string("/"));
    CHECK(!upnp::parseUrl("https://10.0.0.5/", url));
    CHECK(!upnp::parseUrl("http://example.org/", url));
    CHECK(!upnp::parseUrl("http://10.0.0.5:0/", url));
    CHECK(!upnp::parseUrl("http://10.0.0.5:99999/", url));
    CHECK(!upnp::parseUrl("http://10.0.0.5/a\r\nX: y", url));
    CHECK(upnp::isValidRendererSetting("uuid:b88b4ef5-1bd3-46da"));
    CHECK(!upnp::isValidRendererSetting("uuid:"));
    CHECK(!upnp::isValidRendererSetting("uuid:abc def"));
    CHECK(!upnp::isValidRendererSetting("Living room"));
}

MULTIROOM_TEST(upnp_xml_is_read_by_local_name)
{
    std::string text;
    CHECK(upnp::xmlText("<a:Outer x='1'><b:Name y=\"2\">A &amp; &lt;B&gt;</b:Name></a:Outer>", "Name",
                        text));
    CHECK_EQ(text, std::string("A & <B>"));
    CHECK(upnp::xmlText("<Name/>", "Name", text));
    CHECK_EQ(text, std::string());
    CHECK(!upnp::xmlText("<NameTag>x</NameTag>", "Name", text));
    CHECK(!upnp::xmlText("<Name", "Name", text));
    CHECK(!upnp::xmlText("<Name>unfinished", "Name", text));
    CHECK_EQ(upnp::xmlEscape("<a&\"b\">"), std::string("&lt;a&amp;&quot;b&quot;&gt;"));
}

MULTIROOM_TEST(upnp_renderer_is_a_config_setting)
{
    ClientConfig config;
    CHECK(client_config::serialize(config).find("upnpRenderer") == std::string::npos);
    config.upnpRenderer = "uuid:abc-123";
    ClientConfig read;
    std::string error;
    CHECK(client_config::deserialize(client_config::serialize(config), read, error));
    CHECK_EQ(read.upnpRenderer, config.upnpRenderer);
    CHECK(!client_config::deserialize("{\"upnpRenderer\": \"Kitchen\"}", read, error));
}

MULTIROOM_TEST(upnp_backend_offers_one_format_and_refuses_others)
{
    Source source;
    UpnpBackend backend("uuid:not-there");
    const std::vector<AudioDeviceInfo> devices = backend.enumeratePlaybackDevices(CapabilityScan::Full);
    CHECK_EQ(devices.size(), size_t{1});
    CHECK(devices[0].isDefault);
    CHECK(!devices[0].hardwareVolume.available);
    AudioBackendConfig config = configFor(source);
    config.format.sampleRate = 48000;
    CHECK(!backend.open(config));
    CHECK(!backend.lastError().empty());
    CHECK(backend.open(configFor(source)));
    CHECK(!backend.clockSnapshot().isValid());
}

MULTIROOM_TEST(upnp_backend_plays_every_sample_and_stops)
{
    FakeRenderer device;
    Source source;
    UpnpBackend backend(device.url(), quick());
    CHECK(backend.open(configFor(source)));
    CHECK(backend.start());

    // Silence is not worth taking somebody's speaker for.
    std::this_thread::sleep_for(std::chrono::milliseconds(400));
    CHECK(device.actions().empty());
    const AudioClockSnapshot first = backend.clockSnapshot();
    CHECK(first.isValid());
    CHECK(first.quality == AudioClockQuality::Estimated);

    source.loud = true;
    CHECK(waitUntil([&] { return device.received().size() > 200000; }, 5000));
    CHECK_EQ(device.count("SetAVTransportURI"), 1);
    CHECK_EQ(device.count("Play"), 1);

    const AudioClockSnapshot second = backend.clockSnapshot();
    CHECK_NEAR(static_cast<double>(second.deviceFramePosition - first.deviceFramePosition),
               static_cast<double>(second.monotonicTimeNs - first.monotonicTimeNs) * 44100 / 1e9, 5);

    const std::string stream = device.received();
    CHECK(stream.find("Content-Type: audio/wav") != std::string::npos);
    const std::vector<int16_t> samples = samplesOf(stream);
    size_t at = 0;
    while (at < samples.size() && samples[at] == 0)
        ++at;
    CHECK_EQ(samples[at], 1); // the beginning is not lost
    for (size_t i = at + 2; i + 1 < samples.size(); i += 2)
    {
        CHECK_EQ(samples[i], samples[i - 2] == 30000 ? 1 : samples[i - 2] + 1);
        CHECK_EQ(samples[i + 1], -samples[i]);
    }

    backend.stop();
    CHECK_EQ(device.count("Stop"), 1);
    CHECK_EQ(device.actions().size(), size_t{3}); // and nothing about the volume
    CHECK(backend.state() == BackendState::Open);
    CHECK_EQ(backend.underrunCount(), uint64_t{0});
}

MULTIROOM_TEST(upnp_backend_cuts_what_a_slow_start_left_behind)
{
    FakeRenderer device;
    device.behindSeconds = 4;
    Source source;
    UpnpBackend backend(device.url(), quick());
    CHECK(backend.open(configFor(source)));
    CHECK(backend.start());
    source.loud = true;
    std::this_thread::sleep_for(std::chrono::milliseconds(12500));
    backend.stop();

    // One gap, faded on both sides, of about the 2.5 s that were too many.
    const std::vector<int16_t> samples = samplesOf(device.received());
    const double sent = static_cast<double>(samples.size()) / 2 / 44100;
    CHECK_NEAR(sent, 12.4 - 2.8, 0.7);
    CHECK_EQ(device.count("Play"), 1);
}

MULTIROOM_TEST(upnp_backend_lets_go_in_silence_and_comes_back)
{
    FakeRenderer device;
    Source source;
    UpnpBackend backend(device.url(), quick());
    CHECK(backend.open(configFor(source)));
    CHECK(backend.start());
    source.loud = true;
    CHECK(waitUntil([&] { return device.received().size() > 50000; }, 5000));
    source.loud = false;
    CHECK(waitUntil([&] { return device.count("Stop") == 1; }, 4000));
    source.loud = true;
    CHECK(waitUntil([&] { return device.count("Play") == 2; }, 3000));
    CHECK(backend.state() == BackendState::Running);
}

MULTIROOM_TEST(upnp_backend_leaves_a_taken_renderer_alone)
{
    FakeRenderer device;
    Source source;
    UpnpBackend backend(device.url(), quick());
    CHECK(backend.open(configFor(source)));
    CHECK(backend.start());
    source.loud = true;
    CHECK(waitUntil([&] { return device.received().size() > 200000; }, 5000));
    std::this_thread::sleep_for(std::chrono::milliseconds(600)); // ours has been seen
    device.takeOver();
    std::this_thread::sleep_for(std::chrono::milliseconds(3500));
    CHECK_EQ(device.count("Play"), 1);
    CHECK_EQ(device.count("Stop"), 0);
    CHECK_EQ(device.uri(), std::string("http://somebody/else.mp3"));

    // Music starting anew after a pause is the room's own wish.
    source.loud = false;
    std::this_thread::sleep_for(std::chrono::milliseconds(1300));
    CHECK_EQ(device.count("Play"), 1);
    source.loud = true;
    CHECK(waitUntil([&] { return device.count("Play") == 2; }, 3000));

    // Taken again just before the room closes: not stopped either.
    std::this_thread::sleep_for(std::chrono::milliseconds(600));
    device.takeOver();
    backend.stop();
    CHECK_EQ(device.count("Stop"), 0);
}

MULTIROOM_TEST(upnp_backend_respects_a_stop_at_the_device)
{
    FakeRenderer device;
    Source source;
    UpnpBackend backend(device.url(), quick());
    CHECK(backend.open(configFor(source)));
    CHECK(backend.start());
    source.loud = true;
    CHECK(waitUntil([&] { return device.received().size() > 200000; }, 5000));
    std::this_thread::sleep_for(std::chrono::milliseconds(600));
    device.setState("STOPPED");
    std::this_thread::sleep_for(std::chrono::milliseconds(3500));
    CHECK_EQ(device.count("Play"), 1);
    CHECK(backend.state() == BackendState::Running);
}

MULTIROOM_TEST(upnp_backend_restarts_a_lost_stream)
{
    FakeRenderer device;
    Source source;
    UpnpBackend backend(device.url(), quick());
    CHECK(backend.open(configFor(source)));
    CHECK(backend.start());
    source.loud = true;
    CHECK(waitUntil([&] { return device.received().size() > 200000; }, 5000));
    std::this_thread::sleep_for(std::chrono::milliseconds(600));
    const std::string before = device.uri();
    device.loseStream();
    CHECK(waitUntil([&] { return device.count("Play") == 2; }, 5000));
    CHECK(waitUntil([&] { return device.received().size() > 50000; }, 3000));
    CHECK(device.uri() != before);
    CHECK(backend.state() == BackendState::Running);
}

MULTIROOM_TEST(upnp_backend_starts_a_new_stream_before_its_length_ends)
{
    FakeRenderer device;
    Source source;
    UpnpBackend::Timing timing = quick();
    timing.streamBytes = 176400ULL * 7; // due from two seconds on
    UpnpBackend backend(device.url(), timing);
    CHECK(backend.open(configFor(source)));
    CHECK(backend.start());
    source.loud = true;
    CHECK(waitUntil([&] { return device.count("Play") == 2; }, 6000));
    CHECK(backend.state() == BackendState::Running);
}

MULTIROOM_TEST(upnp_backend_fails_when_the_renderer_is_gone_or_refuses)
{
    Source source;
    {
        FakeRenderer device;
        UpnpBackend backend(device.url(), quick());
        CHECK(backend.open(configFor(source)));
        CHECK(backend.start());
        source.loud = true;
        CHECK(waitUntil([&] { return device.received().size() > 200000; }, 5000));
        device.silent = true;
        CHECK(waitUntil([&] { return backend.state() == BackendState::Failed; }, 8000));
        CHECK(!backend.lastError().empty());
    }
    {
        FakeRenderer device;
        device.refusePlay = true;
        UpnpBackend backend(device.url(), quick());
        CHECK(backend.open(configFor(source)));
        CHECK(backend.start());
        CHECK(waitUntil([&] { return backend.state() == BackendState::Failed; }, 5000));
        CHECK(backend.lastError().find("no thanks") != std::string::npos);
    }
}

MULTIROOM_TEST(upnp_stream_is_only_there_for_who_knows_its_path)
{
    FakeRenderer device;
    Source source;
    UpnpBackend backend(device.url(), quick());
    CHECK(backend.open(configFor(source)));
    CHECK(backend.start());
    source.loud = true;
    CHECK(waitUntil([&] { return device.received().size() > 50000; }, 5000));

    upnp::Url url;
    CHECK(upnp::parseUrl(device.uri(), url));
    CHECK(url.path.size() > 32);
    const net::Socket socket = ::socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
    sockaddr_in to;
    std::memset(&to, 0, sizeof(to));
    to.sin_family = AF_INET;
    to.sin_port = htons(url.port);
    ::inet_pton(AF_INET, url.host.c_str(), &to.sin_addr);
    CHECK_EQ(::connect(socket, reinterpret_cast<const sockaddr*>(&to), sizeof(to)), 0);
    const std::string request = "GET /guess.wav HTTP/1.1\r\n\r\n";
    net::transmit(socket, request.data(), static_cast<int>(request.size()));
    char buffer[256] = {};
    CHECK(net::receive(socket, buffer, sizeof(buffer) - 1) > 0);
    net::closeSocket(socket);
    CHECK(std::string(buffer).find("404") != std::string::npos);

    // And the renderer's own stream went on.
    const size_t before = device.received().size();
    CHECK(waitUntil([&] { return device.received().size() > before + 50000; }, 2000));
}
