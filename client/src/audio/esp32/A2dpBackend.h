#pragma once

#include "audio/AudioShutdown.h"
#include "audio/esp32/I2sBackend.h"

#include <atomic>
#include <memory>
#include <string>
#include <thread>
#include <vector>

namespace multiroom {

// The I2S backend, and in headphone mode (bluetooth/esp32/BluedroidReceiver.h)
// in place of its devices one of its own: the Bluetooth headphones, 44.1 kHz in
// 16 bits, which the server resamples to.
//
// The link pulls its audio by the system clock, the crystal esp_timer counts
// too, so that is the device's clock: a thread renders by it whether the
// headphones are connected or not. The room keeps its place in the stream while
// they are away, and they join in when they come back.
class A2dpBackend final : public IAudioBackend
{
public:
    explicit A2dpBackend(const I2sSettings& settings) : i2s_(settings) {}
    ~A2dpBackend() override { close(); }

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
    std::unique_ptr<IHardwareVolume> openHardwareVolume(
        const AudioDeviceInfo& device) const override;

private:
    void renderLoop();
    uint64_t elapsedFrames(int64_t nowUs) const;

    I2sBackend i2s_;
    bool bluetooth_ = false; // the headphones are open, not I2S

    AudioBackendConfig config_;
    uint32_t periodFrames_ = 0;
    std::vector<int16_t> period_;
    std::atomic<BackendState> state_{BackendState::Closed};
    std::atomic<bool> stopRequested_{false};
    std::atomic<uint32_t> underruns_{0};
    int64_t startUs_ = 0;
    uint64_t latencyFrames_ = 0;
    AudioShutdown shutdown_;
    std::thread thread_;
    std::string lastError_;
};

} // namespace multiroom
