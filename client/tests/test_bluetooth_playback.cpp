// BluetoothPlayback against a scripted phone (FakeReceiver) and a sound card
// played by the test (StubBackend). What is real is the takeover, the ring,
// the room's volume on the way out and the device selection it follows.

#include "StubBackend.h"
#include "TestSupport.h"

#include "app/BluetoothPlayback.h"
#include "app/StreamPlayback.h"
#include "config/ClientConfig.h"
#include "matp/Session.h"
#include "net/ServerConnection.h"

#include <cmath>
#include <cstring>
#include <memory>
#include <string>
#include <vector>

using namespace multiroom;

namespace {

const uint32_t kRate = 48000;
const uint64_t kMsNs = 1000000ULL;

AudioFormat phoneFormat()
{
    AudioFormat format;
    format.sampleRate = kRate;
    format.channels = 2;
    format.sampleType = AudioFormat::SampleType::Int16;
    return format;
}

class FakeReceiver final : public IBluetoothReceiver
{
public:
    bool start(std::string&) override { return true; }
    void stop() override {}
    uint32_t receivedFrames() const override { return frames; }
    AudioFormat format() const override { return phoneFormat(); }
    void setSink(Sink next) override { sink = std::move(next); }
    void setName(const std::string&) override {}
    void watchRemoteVolume(bool on) override { watched = on; }
    void setRemoteVolume(double position) override { shown.push_back(position); }
    bool takeRemoteVolume(double& position) override
    {
        if (moved < 0.0)
            return false;
        position = moved;
        moved = -1.0;
        return true;
    }

    // `count` frames of `value` on both channels, as the receiver thread would.
    void deliver(int16_t value, uint32_t count)
    {
        frames += count;
        if (!sink)
            return;
        std::vector<int16_t> samples(static_cast<size_t>(count) * 2, value);
        sink(samples.data(), count);
    }

    uint32_t frames = 0;
    Sink sink;
    bool watched = false;
    std::vector<double> shown; // what was put on the phone's slider
    double moved = -1.0;       // the phone's user moved its slider here
};

class Phone
{
public:
    Phone()
    {
        runtime.config = &config;
        runtime.deviceCache = &cache;
        runtime.deviceSelected = true;
        runtime.formatSelected = true;
        runtime.deviceId = "a";
        runtime.accessMode = AudioAccessMode::Shared;
        addDevice("a");
        addDevice("b");

        std::unique_ptr<multiroomtest::StubBackend> backend(new multiroomtest::StubBackend());
        stub = backend.get();
        std::unique_ptr<FakeReceiver> fake(new FakeReceiver());
        receiver = fake.get();
        playback.reset(new BluetoothPlayback(runtime, std::move(backend), std::move(fake)));
    }

    void addDevice(const std::string& id)
    {
        AudioDeviceInfo device;
        device.id = id;
        device.name = id;
        device.sharedFormats.push_back(phoneFormat());
        cache.devices.push_back(device);
    }

    // The phone streams long enough to take the room: 400 ms of audio.
    bool takeOver()
    {
        receiver->deliver(0, 48);
        playback->poll(nowNs_);
        nowNs_ += 400 * kMsNs;
        receiver->deliver(0, 19200);
        playback->poll(nowNs_);
        return playback->active();
    }

    // Time passes and nothing arrives from the phone.
    void idle(uint64_t ms)
    {
        nowNs_ += ms * kMsNs;
        playback->poll(nowNs_);
    }

    // Feeds `value` and plays it: the last sample the device was handed.
    int16_t play(int16_t value)
    {
        nowNs_ += 10 * kMsNs;
        receiver->deliver(value, 4800);
        playback->poll(nowNs_);
        std::vector<unsigned char> block(48 * 4);
        int16_t last = 0;
        for (int i = 0; i < 100; ++i)
        {
            if (stub->render(block.data(), 48) == 48)
                std::memcpy(&last, block.data() + 47 * 4, 2);
        }
        return last;
    }

    void poll()
    {
        nowNs_ += 10 * kMsNs;
        receiver->deliver(0, 48);
        playback->poll(nowNs_);
    }

    ClientConfig config;
    AudioDeviceCacheData cache;
    ClientRuntime runtime;
    multiroomtest::StubBackend* stub = nullptr; // owned by the playback's engine
    FakeReceiver* receiver = nullptr;           // owned by the playback
    std::unique_ptr<BluetoothPlayback> playback;

private:
    uint64_t nowNs_ = 1000 * kMsNs;
};

} // namespace

MULTIROOM_TEST(bluetooth_playback_plays_the_room_volume_on_the_samples)
{
    Phone phone;
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Software;
    phone.runtime.volumeSet = true;
    phone.runtime.volumeGain = 0.25;
    phone.runtime.volumeMuted = true;
    CHECK(phone.takeOver());
    CHECK_EQ(phone.play(1000), 0);

    phone.runtime.volumeMuted = false;
    phone.runtime.volumeGain = 0.1;
    const int16_t played = phone.play(1000);
    CHECK(played >= 99 && played <= 101);
}

MULTIROOM_TEST(bluetooth_playback_plays_the_room_volume_on_the_hardware_control)
{
    Phone phone;
    phone.cache.devices[0].hardwareVolume.available = true;
    phone.cache.devices[0].hardwareVolume.hasMute = true;
    phone.stub->hardwareVolume.offered = true;
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Hardware;
    phone.runtime.volumeSet = true;
    phone.runtime.volumeGain = 0.25;
    phone.runtime.volumeMuted = true;
    CHECK(phone.takeOver());
    CHECK_EQ(phone.stub->hardwareVolume.opens, 1);
    CHECK_EQ(phone.stub->hardwareVolume.gain, 0.25);
    CHECK(phone.stub->hardwareVolume.muted);
    CHECK_EQ(phone.play(1000), 0);

    phone.runtime.volumeMuted = false;
    phone.runtime.volumeGain = 0.5;
    CHECK_EQ(phone.play(1000), 1000); // the control attenuates, not the samples
    CHECK_EQ(phone.stub->hardwareVolume.gain, 0.5);
    CHECK(!phone.stub->hardwareVolume.muted);
}

MULTIROOM_TEST(bluetooth_playback_puts_a_new_room_s_half_volume_on_an_unset_hardware_control)
{
    Phone phone;
    phone.cache.devices[0].hardwareVolume.available = true;
    phone.stub->hardwareVolume.offered = true;
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Hardware;
    CHECK(phone.takeOver());
    CHECK_EQ(phone.stub->hardwareVolume.sets, 1);
    CHECK(std::fabs(phone.stub->hardwareVolume.gain - hardware_volume::gainForPosition(0.5)) < 1e-9);
    CHECK_EQ(phone.play(1000), 1000); // the control attenuates, not the samples
}

MULTIROOM_TEST(bluetooth_playback_plays_a_new_room_at_half_volume_until_the_server_sets_one)
{
    Phone phone;
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Software;
    CHECK(phone.takeOver());
    const int16_t half = static_cast<int16_t>(1000 * hardware_volume::gainForPosition(0.5));
    int16_t played = phone.play(1000);
    CHECK(played >= half - 1 && played <= half + 1);
    CHECK_EQ(phone.receiver->shown.size(), static_cast<size_t>(1));
    CHECK(std::fabs(phone.receiver->shown.back() - 0.5) < 1e-9);

    // No server to answer: the phone's own move plays here.
    phone.receiver->moved = 0.75;
    const int16_t moved = static_cast<int16_t>(1000 * hardware_volume::gainForPosition(0.75));
    played = phone.play(1000);
    CHECK(played >= moved - 1 && played <= moved + 1);

    // The server's volume wins once it has set one.
    phone.runtime.volumeSet = true;
    phone.runtime.volumeGain = 0.1;
    played = phone.play(1000);
    CHECK(played >= 99 && played <= 101);
}

MULTIROOM_TEST(bluetooth_playback_resets_the_control_when_the_path_leaves_it)
{
    Phone phone;
    phone.cache.devices[0].hardwareVolume.available = true;
    phone.cache.devices[0].hardwareVolume.hasMute = true;
    phone.stub->hardwareVolume.offered = true;
    phone.runtime.audioControl = matp::AudioControl::Auto;
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Hardware;
    phone.runtime.volumeSet = true;
    phone.runtime.volumeGain = 0.25;
    phone.runtime.volumeMuted = true;
    CHECK(phone.takeOver());
    CHECK_EQ(phone.play(1000), 0);

    // Hardware -> Software: the control back to its ceiling, unmuted.
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Software;
    phone.runtime.volumeMuted = false;
    CHECK_EQ(phone.play(1000), 250);
    CHECK_EQ(phone.stub->hardwareVolume.gain, boardGainLimit());
    CHECK(!phone.stub->hardwareVolume.muted);

    // Software -> Hardware -> Disabled: the ceiling, with the room's mute.
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Hardware;
    CHECK_EQ(phone.play(1000), 1000);
    CHECK_EQ(phone.stub->hardwareVolume.gain, 0.25);
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Disabled;
    phone.runtime.volumeMuted = true;
    phone.poll();
    CHECK_EQ(phone.stub->hardwareVolume.gain, boardGainLimit());
    CHECK(phone.stub->hardwareVolume.muted);
}

MULTIROOM_TEST(bluetooth_playback_puts_a_first_default_room_volume_on_the_control)
{
    Phone phone;
    phone.cache.devices[0].hardwareVolume.available = true;
    phone.stub->hardwareVolume.offered = true;
    phone.stub->hardwareVolume.gain = 0.2;
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Hardware;
    CHECK(phone.takeOver());
    CHECK_EQ(phone.stub->hardwareVolume.sets, 1); // a new room's half volume

    phone.runtime.volumeSet = true; // SET_VOLUME 1.0, unmuted: the defaults
    phone.poll();
    CHECK_EQ(phone.stub->hardwareVolume.sets, 2);
    CHECK_EQ(phone.stub->hardwareVolume.gain, 1.0);
}

MULTIROOM_TEST(bluetooth_playback_tries_a_refused_control_again)
{
    Phone phone;
    phone.cache.devices[0].hardwareVolume.available = true;
    phone.cache.devices[0].hardwareVolume.hasMute = true;
    phone.stub->hardwareVolume.offered = true;
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Hardware;
    phone.runtime.volumeSet = true;
    phone.runtime.volumeGain = 0.25;
    phone.runtime.volumeMuted = true;
    CHECK(phone.takeOver());
    CHECK(phone.stub->hardwareVolume.muted);

    phone.stub->hardwareVolume.failNext = 1;
    phone.runtime.volumeMuted = false;
    phone.poll();
    CHECK(phone.stub->hardwareVolume.muted); // refused
    for (int i = 0; i < 110; ++i)            // past the retry interval
        phone.play(0);
    CHECK(!phone.stub->hardwareVolume.muted);
    CHECK_EQ(phone.play(1000), 1000); // the control attenuates, not the samples
}

MULTIROOM_TEST(bluetooth_playback_never_scales_the_samples_under_bit_perfect)
{
    Phone phone;
    phone.cache.devices[0].hardwareVolume.available = true;
    phone.stub->hardwareVolume.offered = true;
    phone.runtime.audioControl = matp::AudioControl::BitPerfect;
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Hardware;
    phone.runtime.volumeSet = true;
    phone.runtime.volumeGain = 0.5;
    CHECK(phone.takeOver());
    CHECK_EQ(phone.play(1000), 1000);

    phone.stub->hardwareVolume.failNext = 1;
    phone.runtime.volumeGain = 0.25;
    CHECK_EQ(phone.play(1000), 1000);
}

MULTIROOM_TEST(bluetooth_playback_resets_a_control_whose_first_write_failed)
{
    Phone phone;
    phone.cache.devices[0].hardwareVolume.available = true;
    phone.cache.devices[0].hardwareVolume.hasMute = true;
    phone.stub->hardwareVolume.offered = true;
    phone.stub->hardwareVolume.muted = true; // what a write that failed halfway left
    phone.stub->hardwareVolume.failNext = 1;
    phone.runtime.audioControl = matp::AudioControl::Auto;
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Hardware;
    phone.runtime.volumeSet = true;
    phone.runtime.volumeGain = 0.25;
    phone.runtime.volumeMuted = true;
    CHECK(phone.takeOver());

    phone.runtime.volumePath.effective = matp::VolumeControlMode::Software;
    phone.runtime.volumeMuted = false;
    CHECK_EQ(phone.play(1000), 250);
    CHECK(!phone.stub->hardwareVolume.muted);
    CHECK_EQ(phone.stub->hardwareVolume.gain, boardGainLimit());
}

MULTIROOM_TEST(bluetooth_playback_stops_scaling_at_once_when_the_room_turns_bit_perfect)
{
    Phone phone;
    phone.cache.devices[0].hardwareVolume.available = true;
    phone.stub->hardwareVolume.offered = true;
    phone.stub->hardwareVolume.failSet = true;
    phone.runtime.audioControl = matp::AudioControl::Auto;
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Hardware;
    phone.runtime.volumeSet = true;
    phone.runtime.volumeGain = 0.25;
    CHECK(phone.takeOver());
    CHECK_EQ(phone.play(1000), 250); // the refused control's stand-in

    phone.runtime.audioControl = matp::AudioControl::BitPerfect;
    CHECK_EQ(phone.play(1000), 1000);
}

MULTIROOM_TEST(bluetooth_playback_moves_to_a_newly_selected_output)
{
    Phone phone;
    CHECK(phone.takeOver());
    CHECK_EQ(phone.stub->lastConfig.deviceId, std::string("a"));

    phone.runtime.deviceId = "b";
    phone.poll();
    CHECK(phone.playback->active());
    CHECK_EQ(phone.stub->openCalls, 2);
    CHECK_EQ(phone.stub->lastConfig.deviceId, std::string("b"));
    CHECK_EQ(phone.play(1000), 1000);
}

MULTIROOM_TEST(bluetooth_playback_gives_the_room_back_for_an_output_without_the_phone_rate)
{
    Phone phone;
    CHECK(phone.takeOver());
    phone.cache.devices[1].sharedFormats[0].sampleRate = 44100;

    phone.runtime.deviceId = "b";
    phone.poll();
    CHECK(!phone.playback->active());
    CHECK_EQ(phone.stub->openCalls, 1);
}

MULTIROOM_TEST(bluetooth_playback_takes_the_room_again_when_a_playable_output_returns)
{
    Phone phone;
    CHECK(phone.takeOver());
    phone.cache.devices[1].sharedFormats[0].sampleRate = 44100;
    phone.runtime.deviceId = "b";
    phone.poll();
    CHECK(!phone.playback->active());

    // The phone never pauses: the output it can play on is selected again.
    for (int i = 0; i < 10; ++i)
        phone.poll();
    CHECK(!phone.playback->active());
    phone.runtime.deviceId = "a";
    phone.poll();
    CHECK(phone.playback->active());
    CHECK_EQ(phone.stub->openCalls, 2);
    CHECK_EQ(phone.stub->lastConfig.deviceId, std::string("a"));
    CHECK_EQ(phone.play(1000), 1000);
}

MULTIROOM_TEST(bluetooth_playback_leaves_the_room_alone_for_a_short_phone_sound)
{
    Phone phone;
    // A 10 ms notification, then nothing: it is over before any sink.
    phone.receiver->deliver(0, 480);
    phone.idle(0);
    for (int i = 0; i < 20; ++i)
    {
        phone.idle(100);
        CHECK(!phone.playback->active());
    }

    // Short sounds more than a second apart do not add up to playback.
    for (int i = 0; i < 5; ++i)
    {
        phone.receiver->deliver(0, 4800);
        phone.idle(1100);
        CHECK(!phone.playback->active());
    }

    // Music that keeps coming still takes it.
    CHECK(phone.takeOver());
}

MULTIROOM_TEST(bluetooth_playback_switched_on_as_the_phone_stops_leaves_the_next_stream_free)
{
    ServerConnection connection;
    matp::Session session(connection, matp::Identity{}, {});
    Phone phone;
    phone.runtime.session = &session;
    CHECK(phone.takeOver());
    CHECK_EQ(std::string(session.localSource()), std::string("bluetooth"));

    // The room is switched on in the poll that also sees the phone's silence.
    std::string error;
    CHECK(session.setPower(true, error));
    phone.idle(3000);
    CHECK(!phone.playback->active());
    CHECK_EQ(std::string(session.localSource()), std::string());

    // That phone stream is over: the next one is not held back.
    CHECK(phone.takeOver());
}

MULTIROOM_TEST(bluetooth_playback_needs_a_selected_format_and_takes_the_room_once_there_is_one)
{
    Phone phone;
    // Device selection found no format for audioAccessMode exclusive-only.
    phone.runtime.formatSelected = false;
    CHECK(!phone.takeOver());
    CHECK_EQ(phone.stub->openCalls, 0);

    phone.runtime.formatSelected = true;
    phone.poll();
    CHECK(phone.playback->active());
    CHECK_EQ(phone.stub->openCalls, 1);
}

MULTIROOM_TEST(bluetooth_playback_shows_the_room_volume_on_the_phone)
{
    Phone phone;
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Software;
    phone.runtime.volumeSet = true;
    phone.runtime.volumeGain = 0.25;
    CHECK(phone.takeOver());
    CHECK(phone.receiver->watched);
    CHECK_EQ(phone.receiver->shown.size(), static_cast<size_t>(1));
    CHECK(std::fabs(phone.receiver->shown.back() - hardware_volume::positionForGain(0.25)) < 1e-9);

    // The app or the server changes the room's volume: the phone follows.
    phone.runtime.volumeGain = 0.5;
    phone.poll();
    CHECK_EQ(phone.receiver->shown.size(), static_cast<size_t>(2));
    CHECK(std::fabs(phone.receiver->shown.back() - hardware_volume::positionForGain(0.5)) < 1e-9);

    // The phone stops: its slider is let go.
    phone.idle(4000);
    CHECK(!phone.playback->active());
    CHECK(!phone.receiver->watched);
}

MULTIROOM_TEST(bluetooth_playback_does_not_echo_the_phones_own_volume_move)
{
    Phone phone;
    phone.runtime.volumePath.effective = matp::VolumeControlMode::Software;
    phone.runtime.volumeSet = true;
    phone.runtime.volumeGain = 0.25;
    CHECK(phone.takeOver());
    CHECK_EQ(phone.receiver->shown.size(), static_cast<size_t>(1));

    // The phone's user moves the slider; the server's answer is that move,
    // not a change to put back on the phone.
    phone.receiver->moved = 0.5;
    phone.poll();
    phone.runtime.volumeGain = hardware_volume::gainForPosition(0.5) * 0.9; // a zone below 100 %
    phone.poll();
    CHECK_EQ(phone.receiver->shown.size(), static_cast<size_t>(1));

    // Later changes are the room's again.
    for (int i = 0; i < 250; ++i)
        phone.poll();
    phone.runtime.volumeGain = 0.1;
    phone.poll();
    CHECK_EQ(phone.receiver->shown.size(), static_cast<size_t>(2));
}
