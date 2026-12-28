#include "audio/esp32/A2dpBackend.h"

#include "bluetooth/esp32/BluedroidReceiver.h"

#include "esp_pthread.h"
#include "esp_timer.h"

#include <chrono>
#include <cstring>

namespace multiroom {
namespace {

const char* const kDeviceId = "bluetooth";

AudioFormat linkFormat()
{
    AudioFormat format;
    format.sampleRate = bluetooth_esp32::kOutputRate;
    format.channels = 2;
    format.sampleType = AudioFormat::SampleType::Int16;
    return format;
}

} // namespace

std::vector<AudioDeviceInfo> A2dpBackend::enumeratePlaybackDevices(CapabilityScan scan)
{
    if (!bluetooth_esp32::headphoneMode())
        return i2s_.enumeratePlaybackDevices(scan);
    // Alone: the device chosen in client.json is not found and so falls back to
    // this one, and is the choice again when headphone mode ends.
    AudioDeviceInfo device;
    device.id = kDeviceId;
    device.name = bluetooth_esp32::headphonesName();
    device.description = "Bluetooth headphones or speaker";
    device.isDefault = true;
    device.exclusiveFormats.push_back(linkFormat());
    return {device};
}

bool A2dpBackend::open(const AudioBackendConfig& config)
{
    close();
    bluetooth_ = config.deviceId == kDeviceId ||
                 (config.deviceId.empty() && bluetooth_esp32::headphoneMode());
    if (!bluetooth_)
        return i2s_.open(config);

    if (config.renderCallback == nullptr || !(config.format == linkFormat()))
    {
        lastError_ = "Bluetooth headphones play " + describeFormat(linkFormat()) + " only";
        return false;
    }
    lastError_.clear();
    config_ = config;
    periodFrames_ =
        config.requestedBufferFrames > 0 ? config.requestedBufferFrames : config.format.sampleRate / 100;
    period_.assign(static_cast<size_t>(periodFrames_) * 2, 0);
    underruns_.store(0);
    state_.store(BackendState::Open);
    return true;
}

bool A2dpBackend::start()
{
    if (!bluetooth_)
        return i2s_.start();
    if (state() == BackendState::Running)
        return true;
    if (state() != BackendState::Open)
    {
        lastError_ = "device is not open";
        return false;
    }
    shutdown_.prepare(config_.format);
    stopRequested_.store(false);
    startUs_ = esp_timer_get_time();
    // Fixed for the run: the frame axis must not jump with a report.
    latencyFrames_ = static_cast<uint64_t>(bluetooth_esp32::outputLatencyMs()) *
                     config_.format.sampleRate / 1000;
    state_.store(BackendState::Running);
    bluetooth_esp32::setOutputRunning(true);

    // As the I2S render thread.
    esp_pthread_cfg_t threadConfig = esp_pthread_get_default_config();
    threadConfig.stack_size = 4096;
    threadConfig.prio = 20;
    threadConfig.pin_to_core = 1;
    threadConfig.thread_name = "client_a2dp";
    esp_pthread_set_cfg(&threadConfig);
    thread_ = std::thread(&A2dpBackend::renderLoop, this);
    const esp_pthread_cfg_t defaults = esp_pthread_get_default_config();
    esp_pthread_set_cfg(&defaults);
    return true;
}

uint64_t A2dpBackend::elapsedFrames(int64_t nowUs) const
{
    return static_cast<uint64_t>(nowUs - startUs_) * config_.format.sampleRate / 1000000;
}

void A2dpBackend::renderLoop()
{
    uint64_t rendered = 0;
    while (true)
    {
        shutdown_.begin(stopRequested_.load());
        if (shutdown_.finished() || (shutdown_.active() && shutdown_.remainingMs() == 0))
            return;
        if (rendered > elapsedFrames(esp_timer_get_time()))
        {
            std::this_thread::sleep_for(std::chrono::milliseconds(2));
            continue;
        }
        const uint32_t filled = shutdown_.render(config_.renderCallback, config_.userData,
                                                 period_.data(), periodFrames_);
        if (filled < periodFrames_)
        {
            std::memset(period_.data() + static_cast<size_t>(filled) * 2, 0,
                        static_cast<size_t>(periodFrames_ - filled) * 2 * sizeof(int16_t));
            underruns_.fetch_add(1);
        }
        bluetooth_esp32::feed(period_.data(), periodFrames_);
        rendered += periodFrames_;
    }
}

void A2dpBackend::stop()
{
    if (!bluetooth_)
        return i2s_.stop();
    if (!thread_.joinable())
        return;
    stopRequested_.store(true);
    thread_.join();
    bluetooth_esp32::setOutputRunning(false);
    state_.store(BackendState::Open);
}

void A2dpBackend::close()
{
    stop();
    if (!bluetooth_)
        return i2s_.close();
    state_.store(BackendState::Closed);
    bluetooth_ = false;
}

BackendState A2dpBackend::state() const
{
    return bluetooth_ ? state_.load() : i2s_.state();
}

AudioFormat A2dpBackend::currentFormat() const
{
    return bluetooth_ ? config_.format : i2s_.currentFormat();
}

uint32_t A2dpBackend::bufferFrames() const
{
    return bluetooth_ ? periodFrames_ : i2s_.bufferFrames();
}

AudioClockSnapshot A2dpBackend::clockSnapshot()
{
    if (!bluetooth_)
        return i2s_.clockSnapshot();
    AudioClockSnapshot snapshot;
    if (state() != BackendState::Running)
        return snapshot;
    const int64_t nowUs = esp_timer_get_time();
    const uint64_t elapsed = elapsedFrames(nowUs);
    if (elapsed <= latencyFrames_)
        return snapshot; // nothing has reached the ear yet
    snapshot.deviceFramePosition = elapsed - latencyFrames_;
    snapshot.monotonicTimeNs = static_cast<uint64_t>(nowUs) * 1000ULL;
    snapshot.nominalSampleRate = config_.format.sampleRate;
    snapshot.quality = AudioClockQuality::Driver;
    return snapshot;
}

uint64_t A2dpBackend::underrunCount() const
{
    return bluetooth_ ? underruns_.load() : i2s_.underrunCount();
}

std::string A2dpBackend::lastError() const
{
    return bluetooth_ ? lastError_ : i2s_.lastError();
}

std::unique_ptr<IHardwareVolume> A2dpBackend::openHardwareVolume(const AudioDeviceInfo& device) const
{
    return i2s_.openHardwareVolume(device); // none for the headphones
}

} // namespace multiroom
