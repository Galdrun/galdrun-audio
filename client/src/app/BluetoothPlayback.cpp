#include "app/BluetoothPlayback.h"

#include "app/StreamPlayback.h"
#include "audio/AudioBackend.h"
#include "audio/AudioDeviceCache.h"
#if defined(__linux__) && !defined(ESP_PLATFORM)
#include "config/BoardConfig.h"
#endif
#include "matp/Session.h"
#include "util/Logger.h"

#include <cstring>
#include <string>
#include <utility>

namespace multiroom {
namespace {

// Room for the phone's jitter. The phone's clock and the sound card's are not
// locked: when the ring runs full, frames are dropped; when it runs empty, the
// device plays a short silence. Either is a rare, short glitch.
const uint32_t kRingMs = 500;
// A source must stream this long before it takes the room...
const uint64_t kTakeOverNs = 300000000ULL;
// ...and is let go after this long without audio (a pause, or a disconnect).
const uint64_t kReleaseNs = 3000000000ULL;
// A break this long starts the run over: a takeover counts only audio that
// keeps coming (BlueALSA delivers every 20 ms, the loop polls within 200 ms),
// not short sounds such as notifications some seconds apart.
const uint64_t kGapNs = 1000000000ULL;
// A device control that refused the room's volume is tried again this often.
const uint64_t kVolumeRetryNs = 1000000000ULL;
// After the phone's slider moved: the room's volume that comes back from the
// server is that move, not a change to show on the phone.
const uint64_t kPhoneEchoNs = 2000000000ULL;

// The phone sends 16-bit; widen into the device's layout. A sample type with
// no 16-bit form on the card is chosen from the device's list below.
void convert(const int16_t* in, uint32_t samples, AudioFormat::SampleType type, unsigned char* out)
{
    for (uint32_t i = 0; i < samples; ++i)
    {
        const int32_t sample = in[i];
        switch (type)
        {
        case AudioFormat::SampleType::Int16:
            std::memcpy(out, &in[i], 2);
            out += 2;
            break;
        case AudioFormat::SampleType::Int24:
        {
            const int32_t value = sample * 256;
            out[0] = static_cast<unsigned char>(value);
            out[1] = static_cast<unsigned char>(value >> 8);
            out[2] = static_cast<unsigned char>(value >> 16);
            out += 3;
            break;
        }
        case AudioFormat::SampleType::Int24In32:
        case AudioFormat::SampleType::Int32:
        {
            const int32_t value = sample * (type == AudioFormat::SampleType::Int32 ? 65536 : 256);
            std::memcpy(out, &value, 4);
            out += 4;
            break;
        }
        case AudioFormat::SampleType::Float32:
        {
            const float value = static_cast<float>(sample) / 32768.0f;
            std::memcpy(out, &value, 4);
            out += 4;
            break;
        }
        }
    }
}

bool usableOutput(const ClientRuntime& runtime)
{
    return runtime.deviceSelected && runtime.formatSelected;
}

// The selected device's format at the phone's rate, 16-bit if it has one.
// Nothing when device selection found no format for the configured access
// mode: exclusive-only then means no playback, not the shared mixer.
bool deviceFormat(const ClientRuntime& runtime, uint32_t sampleRate, AudioFormat& out)
{
    const AudioDeviceInfo* device = usableOutput(runtime)
                                        ? runtime.deviceCache->findById(runtime.deviceId)
                                        : nullptr;
    if (device == nullptr)
        return false;
    bool found = false;
    for (const AudioFormat& format : device->formats(runtime.accessMode))
    {
        if (format.sampleRate != sampleRate || format.channels != 2)
            continue;
        if (!found || format.sampleType == AudioFormat::SampleType::Int16)
            out = format;
        found = true;
    }
    return found;
}

} // namespace

void BluetoothPlayback::VolumeSource::prepare(const AudioFormat& format)
{
    ring_.prepare(format);
    volume_.prepare(format);
    cursor_ = 0;
}

uint32_t BluetoothPlayback::VolumeSource::render(void* buffer, uint32_t frameCount)
{
    const uint32_t filled = ring_.render(buffer, frameCount);
    volume_.process(buffer, filled, cursor_);
    if (filled < frameCount) // the backend silences the rest
        volume_.silence(frameCount - filled, cursor_ + filled);
    cursor_ += frameCount;
    return filled;
}

BluetoothPlayback::BluetoothPlayback(ClientRuntime& runtime)
    : BluetoothPlayback(runtime, createPlatformAudioBackend(runtime.config->i2s, runtime.config->upnpRenderer), nullptr)
{
}

BluetoothPlayback::BluetoothPlayback(ClientRuntime& runtime, std::unique_ptr<IAudioBackend> backend,
                                     std::unique_ptr<IBluetoothReceiver> receiver)
    : runtime_(runtime),
      receiver_(std::move(receiver)),
      ringSource_(ring_, kRingMs),
      source_(ringSource_, volume_),
      engine_(std::move(backend)),
      supervisor_(engine_, [this](AudioEngine::Settings& settings, std::string& error) {
          if (!usableOutput(runtime_))
          {
              error = "no usable audio playback device";
              return false;
          }
          settings.deviceId = runtime_.deviceId;
          settings.format = format_;
          settings.accessMode = runtime_.accessMode;
          return true;
      })
{
    engine_.setSource(&source_);
    PlaybackSupervisor::Hooks hooks;
    // The receiver thread is the ring's producer, attached only while the
    // device is open: the ring is reconfigured by every open.
    hooks.onOpened = [this](const AudioFormat& granted) {
        const AudioFormat::SampleType type = granted.sampleType;
        const uint32_t bytesPerFrame = granted.bytesPerFrame();
        receiver_->setSink([this, type, bytesPerFrame](const int16_t* frames, uint32_t count) {
            unsigned char block[4096];
            const uint32_t perBlock = sizeof(block) / bytesPerFrame;
            while (count > 0)
            {
                const uint32_t chunk = count < perBlock ? count : perBlock;
                convert(frames, chunk * 2, type, block);
                ring_.push(block, chunk); // full: dropped (see kRingMs)
                frames += chunk * 2;
                count -= chunk;
            }
        });

        // The device's own volume control, as StreamPlayback opens it.
        hardwareVolume_.reset();
        hardwareMute_ = false;
        const AudioDeviceInfo* device = runtime_.deviceCache != nullptr
                                            ? runtime_.deviceCache->findById(runtime_.deviceId)
                                            : nullptr;
        if (device != nullptr && device->hardwareVolume.available && engine_.backend() != nullptr)
        {
            hardwareVolume_ = engine_.backend()->openHardwareVolume(*device);
            hardwareMute_ = hardwareVolume_ && device->hardwareVolume.hasMute;
        }
        deviceOpen_ = true;
        applyVolume();
    };
    hooks.onClosed = [this]() {
        receiver_->setSink(IBluetoothReceiver::Sink());
        deviceOpen_ = false;
        hardwareVolume_.reset();
        hardwareMute_ = false;
    };
    supervisor_.setHooks(hooks);
}

BluetoothPlayback::~BluetoothPlayback()
{
    if (playing_)
        release(false);
    if (receiver_)
        receiver_->stop();
}

void BluetoothPlayback::start()
{
#if defined(__linux__) && !defined(ESP_PLATFORM)
    if (!board_config::enabled(board_config::current(), "bluetooth"))
        return;
#endif
    receiver_ = createPlatformBluetoothReceiver();
    std::string error;
    if (receiver_ && !receiver_->start(error))
    {
        MULTIROOM_WARN("bluetooth receiver: %s", error.c_str());
        receiver_.reset();
    }
}

void BluetoothPlayback::poll(uint64_t nowNs)
{
    if (!receiver_)
        return;
    if (runtime_.config->name != name_)
    {
        name_ = runtime_.config->name;
        receiver_->setName(name_);
    }

    const uint32_t frames = receiver_->receivedFrames();
    const bool arrived = frames != lastFrames_;
    if (arrived)
    {
        if (!streaming_ || nowNs - lastAudioNs_ >= kGapNs)
        {
            streamingSinceNs_ = nowNs;
            runStartFrames_ = lastFrames_;
        }
        lastFrames_ = frames;
        streaming_ = true;
        lastAudioNs_ = nowNs;
    }
    else if (streaming_ && nowNs - lastAudioNs_ >= kReleaseNs)
    {
        streaming_ = false;
        suppressed_ = false;
        refused_ = false;
    }

    if (playing_)
    {
        matp::Session* session = runtime_.session;
        // Before the phone's silence: a room switched on in the same poll has
        // already left Bluetooth, so release(true) would not resume it.
        if (session != nullptr && *session->localSource() == '\0')
        {
            // Switched on by the user or the server while the phone plays.
            MULTIROOM_INFO("bluetooth: room switched on; phone audio stopped");
            // A phone that has stopped has no stream left to hold back.
            suppressed_ = streaming_;
            release(false);
            session->resumeStream();
        }
        else if (!streaming_)
        {
            MULTIROOM_INFO("bluetooth: the phone stopped; returning the room");
            release(true);
        }
        else if ((receiver_->format().isValid() &&
                  receiver_->format().sampleRate != format_.sampleRate) ||
                 !usableOutput(runtime_) || runtime_.deviceId != deviceId_ ||
                 runtime_.accessMode != accessMode_)
        {
            // The phone renegotiated (another codec or rate), or another output
            // was selected: reopen at the format the two have now.
            supervisor_.stop();
            playing_ = false;
            takeOver(nowNs);
            if (!playing_)
                release(true); // the new rate is not playable here
        }
        else
        {
            supervisor_.poll(nowNs);
            syncPhoneVolume(nowNs);
            if ((!volumeApplied_ && nowNs >= volumeRetryNs_) ||
                roomGain() != appliedGain_ || runtime_.volumeMuted != appliedMuted_ ||
                runtime_.volumeSet != appliedSet_ ||
                runtime_.volumePath.effective != appliedPath_ ||
                runtime_.audioControl != appliedAudioControl_)
            {
                applyVolume();
                if (!volumeApplied_)
                    volumeRetryNs_ = nowNs + kVolumeRetryNs;
            }
        }
        return;
    }

    if (refused_ && (usableOutput(runtime_) != refusedDeviceSelected_ ||
                     runtime_.deviceId != refusedDeviceId_ ||
                     runtime_.accessMode != refusedAccessMode_ ||
                     receiver_->format().sampleRate != refusedRate_))
        refused_ = false;
    // Audio still arriving, and enough of it in this run to be playback: a
    // burst that ended before a sink was attached has nothing to play.
    const uint64_t takeOverFrames =
        static_cast<uint64_t>(receiver_->format().sampleRate) * kTakeOverNs / 1000000000ULL;
    if (arrived && streaming_ && !suppressed_ && !refused_ &&
        nowNs - streamingSinceNs_ >= kTakeOverNs &&
        static_cast<uint32_t>(frames - runStartFrames_) >= takeOverFrames)
        takeOver(nowNs);
}

void BluetoothPlayback::takeOver(uint64_t nowNs)
{
    const AudioFormat received = receiver_->format();
    if (!received.isValid() || !deviceFormat(runtime_, received.sampleRate, format_))
    {
        MULTIROOM_WARN("bluetooth: %s cannot be played on the selected device",
                       describeFormat(received).c_str());
        refused_ = true;
        refusedDeviceSelected_ = usableOutput(runtime_);
        refusedDeviceId_ = runtime_.deviceId;
        refusedAccessMode_ = runtime_.accessMode;
        refusedRate_ = received.sampleRate;
        return;
    }
    deviceId_ = runtime_.deviceId;
    accessMode_ = runtime_.accessMode;
    matp::Session* session = runtime_.session;
    std::string error;
    // Releases the server's stream and the sound card synchronously, and
    // tells the server the room plays Bluetooth.
    if (session != nullptr && !session->setBluetooth(true, error))
        MULTIROOM_WARN("bluetooth: %s", error.c_str());

    MULTIROOM_INFO("bluetooth: playing the phone's audio as %s", describeFormat(format_).c_str());
    playing_ = true;
    // The phone's slider shows the room's volume from the start.
    receiver_->watchRemoteVolume(true);
    phoneEchoUntilNs_ = 0;
    phoneGain_ = -1.0;
    syncPhoneVolume(nowNs);
    if (!supervisor_.start(nowNs, error))
        MULTIROOM_WARN("bluetooth playback is not up yet: %s", error.c_str());
}

void BluetoothPlayback::release(bool restorePower)
{
    supervisor_.stop();
    playing_ = false;
    receiver_->watchRemoteVolume(false);
    std::string error;
    if (restorePower && runtime_.session != nullptr &&
        !runtime_.session->setBluetooth(false, error))
        MULTIROOM_WARN("bluetooth: %s", error.c_str());
}

// The phone's slider is the room's volume, both ways: a move on the phone
// goes to the server as the room's volume (an input's SetVolume, so the server
// keeps it as it keeps a knob's), and a change from the server is shown on the
// phone. The room's volume stays where the phone left it when it stops.
// Until the server set a volume, the phone's moves play here as well.
void BluetoothPlayback::syncPhoneVolume(uint64_t nowNs)
{
    double position = 0.0;
    if (receiver_->takeRemoteVolume(position))
    {
        localGain_ = hardware_volume::gainForPosition(position);
        matp::InputActionEvent event;
        event.inputId = "bluetooth";
        event.binding.action = matp::InputAction::SetVolume;
        event.binding.value = position;
        event.binding.scope = matp::VolumeScope::Room;
        if (runtime_.session != nullptr && runtime_.session->sendInputAction(event))
            MULTIROOM_INFO("bluetooth: the phone set the room's volume to %.0f %%", position * 100.0);
        phoneEchoUntilNs_ = nowNs + kPhoneEchoNs;
    }
    if (roomGain() != phoneGain_)
    {
        phoneGain_ = roomGain();
        if (nowNs >= phoneEchoUntilNs_)
            receiver_->setRemoteVolume(hardware_volume::positionForGain(phoneGain_));
    }
}

double BluetoothPlayback::roomGain() const
{
    return runtime_.volumeSet ? runtime_.volumeGain : localGain_;
}

void BluetoothPlayback::applyVolume()
{
    // Without an open device: the next one applies it when it opens.
    volumeApplied_ = false;
    if (!deviceOpen_)
        return;
    const double gain = hardware_volume::clampGain(roomGain());
    const bool muted = runtime_.volumeMuted;
    const matp::VolumeControlMode path = runtime_.volumePath.effective;
    appliedGain_ = roomGain();
    appliedMuted_ = muted;
    appliedSet_ = runtime_.volumeSet;
    appliedPath_ = path;
    appliedAudioControl_ = runtime_.audioControl;

    // The paths StreamPlayback::applyVolume() plays it on: Hardware sets the
    // device's control, Disabled only its mute switch. A mute switch the server
    // never set is left where it was; a level takes the room's volume.
    const bool level = hardwareVolume_ && path == matp::VolumeControlMode::Hardware;
    const bool muteSwitch =
        hardwareVolume_ && hardwareMute_ && path == matp::VolumeControlMode::Disabled;
    if (muteSwitch && !runtime_.volumeSet)
    {
        volume_.set(1.0, false);
        volumeApplied_ = true;
        return;
    }

    // As StreamPlayback::updateVolumePath(): a path that stops playing the
    // room's level on the control puts it back to the board's ceiling, and one
    // that stops using its switch takes the mute off (Disabled keeps the
    // room's mute there), so the path that follows does not attenuate twice.
    // A write that fails may still have changed part of the control (Connector
    // 3 mutes before it sets the level), so it is owed a reset as well.
    std::string error;
    bool controlSet = true;
    if (level)
    {
        controlSet = hardwareVolume_->set(gain * boardGainLimit(), muted, error);
        control_ = Control::Level;
    }
    else if (muteSwitch)
    {
        controlSet = control_ == Control::Level
                         ? hardwareVolume_->set(boardGainLimit(), muted, error)
                         : hardwareVolume_->setMute(muted, error);
        if (controlSet || control_ == Control::Untouched)
            control_ = Control::Mute;
    }
    else if (hardwareVolume_ && control_ != Control::Untouched)
    {
        controlSet = control_ == Control::Level
                         ? hardwareVolume_->set(boardGainLimit(), false, error)
                         : hardwareVolume_->setMute(false, error);
        if (controlSet)
            control_ = Control::Untouched;
    }

    if (controlSet)
    {
        volumeApplied_ = true;
        volumeRetryNs_ = 0;
        // A control's lowest step need not be silence: the samples make a mute
        // or a gain of 0 silent.
        if (level)
        {
            volume_.set(1.0, muted || gain <= 0.0);
            return;
        }
        if (muteSwitch)
        {
            volume_.set(1.0, false);
            return;
        }
    }
    else if (volumeRetryNs_ == 0) // the first refusal; retries log quietly
    {
        MULTIROOM_WARN("bluetooth volume: %s; played on the samples until the control takes it",
                       error.c_str());
    }
    else
    {
        MULTIROOM_DEBUG("bluetooth volume: %s; tried again", error.c_str());
    }

    // Software, no control, or one that refused and is tried again from the
    // poll. The mute always plays on the samples; the gain only on Software,
    // or in place of Hardware -- never under bitPerfect (section 59).
    const bool scale = path == matp::VolumeControlMode::Software ||
                       (path == matp::VolumeControlMode::Hardware &&
                        runtime_.audioControl != matp::AudioControl::BitPerfect);
    const double samples = !scale ? 1.0 : hardwareVolume_ ? gain : gain * boardGainLimit();
    volume_.set(samples, muted);
}

} // namespace multiroom
