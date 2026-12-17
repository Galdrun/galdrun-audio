#include "bluetooth/linux/BluealsaReceiver.h"

#include "util/Logger.h"

#include <alsa/asoundlib.h>
#include <dirent.h>
#include <spawn.h>
#include <sys/wait.h>

#include <algorithm>
#include <cerrno>
#include <chrono>
#include <cmath>
#include <cstring>
#include <string>
#include <vector>

extern char** environ;

namespace multiroom {
namespace {

// The most recently connected device's A2DP stream; for a capture PCM that is
// the sink side, i.e. a phone sending to us. Software volume off: the phone's
// volume is the room's (runVolume), not a second attenuation of its samples.
const char* const kPcmName = "bluealsa:DEV=00:00:00:00:00:00,PROFILE=a2dp,SOFTVOL=off";
// bluez-alsa's control plugin; a phone's volume is its "... A2DP Capture
// Volume", 0..127 as AVRCP's absolute volume.
const char* const kCtlName = "bluealsa";
const char* const kPhoneVolumeSuffix = "A2DP Capture Volume";
const int kMaxRemoteVolume = 127;
const char* const kHelper = "/usr/sbin/galdrun-bluetooth";
const unsigned kPeriodUs = 20000;
const unsigned kBufferUs = 200000;

// The ACL links, each "hci0:<handle>", joined; empty with none. Opening the
// plugin with no phone stream fails and makes alsa-lib print to stderr, once a
// try: the loop below only tries with a link, and seldom on links that failed
// (headphones this device plays to are a link without a phone stream).
std::string links()
{
    DIR* directory = ::opendir("/sys/class/bluetooth");
    if (directory == nullptr)
        return std::string();
    std::vector<std::string> names;
    while (const dirent* entry = ::readdir(directory))
    {
        if (std::strchr(entry->d_name, ':') != nullptr)
            names.push_back(entry->d_name);
    }
    ::closedir(directory);
    std::sort(names.begin(), names.end());
    std::string joined;
    for (const std::string& name : names)
        joined += name + " ";
    return joined;
}

// "bluealsa" is wrapped in plug. With resampling off it offers exactly the
// transport's rate, so the first one is it.
bool configure(snd_pcm_t* pcm, unsigned& rate, snd_pcm_uframes_t& period)
{
    snd_pcm_hw_params_t* params = nullptr;
    snd_pcm_hw_params_alloca(&params);
    unsigned periodUs = kPeriodUs;
    unsigned bufferUs = kBufferUs;
    int dir = 0;
    return snd_pcm_hw_params_any(pcm, params) >= 0 &&
           snd_pcm_hw_params_set_rate_resample(pcm, params, 0) >= 0 &&
           snd_pcm_hw_params_set_access(pcm, params, SND_PCM_ACCESS_RW_INTERLEAVED) >= 0 &&
           snd_pcm_hw_params_set_format(pcm, params, SND_PCM_FORMAT_S16_LE) >= 0 &&
           snd_pcm_hw_params_set_channels(pcm, params, 2) >= 0 &&
           snd_pcm_hw_params_set_rate_first(pcm, params, &rate, &dir) >= 0 &&
           snd_pcm_hw_params_set_buffer_time_near(pcm, params, &bufferUs, &dir) >= 0 &&
           snd_pcm_hw_params_set_period_time_near(pcm, params, &periodUs, &dir) >= 0 &&
           snd_pcm_hw_params(pcm, params) >= 0 &&
           snd_pcm_hw_params_get_period_size(params, &period, &dir) >= 0 && period > 0;
}

// The first phone volume element of `ctl`, with its channel count.
bool findPhoneVolume(snd_ctl_t* ctl, snd_ctl_elem_id_t* id, unsigned& channels)
{
    snd_ctl_elem_list_t* list = nullptr;
    snd_ctl_elem_list_alloca(&list);
    if (snd_ctl_elem_list(ctl, list) < 0 || snd_ctl_elem_list_get_count(list) == 0 ||
        snd_ctl_elem_list_alloc_space(list, snd_ctl_elem_list_get_count(list)) < 0)
        return false;
    bool found = false;
    if (snd_ctl_elem_list(ctl, list) >= 0)
    {
        const size_t suffix = std::strlen(kPhoneVolumeSuffix);
        for (unsigned i = 0; i < snd_ctl_elem_list_get_used(list) && !found; ++i)
        {
            const char* name = snd_ctl_elem_list_get_name(list, i);
            const size_t length = std::strlen(name);
            if (length >= suffix && std::strcmp(name + length - suffix, kPhoneVolumeSuffix) == 0)
            {
                snd_ctl_elem_list_get_id(list, i, id);
                found = true;
            }
        }
    }
    snd_ctl_elem_list_free_space(list);
    snd_ctl_elem_info_t* info = nullptr;
    snd_ctl_elem_info_alloca(&info);
    snd_ctl_elem_info_set_id(info, id);
    if (!found || snd_ctl_elem_info(ctl, info) < 0)
        return false;
    channels = snd_ctl_elem_info_get_count(info);
    return channels > 0;
}

} // namespace

BluealsaReceiver::~BluealsaReceiver()
{
    stop();
}

bool BluealsaReceiver::start(std::string& error)
{
    (void)error;
    if (thread_.joinable())
        return true;
    stop_.store(false);
    thread_ = std::thread([this] { run(); });
    nameThread_ = std::thread([this] { runNames(); });
    volumeThread_ = std::thread([this] { runVolume(); });
    return true;
}

void BluealsaReceiver::stop()
{
    {
        std::lock_guard<std::mutex> lock(nameMutex_);
        stop_.store(true);
    }
    nameChanged_.notify_all();
    if (thread_.joinable())
        thread_.join();
    if (nameThread_.joinable())
        nameThread_.join();
    if (volumeThread_.joinable())
        volumeThread_.join();
}

uint32_t BluealsaReceiver::receivedFrames() const
{
    return received_.load(std::memory_order_relaxed);
}

AudioFormat BluealsaReceiver::format() const
{
    AudioFormat format;
    format.sampleRate = sampleRate_.load(std::memory_order_relaxed);
    format.channels = format.sampleRate != 0 ? 2 : 0;
    format.sampleType = AudioFormat::SampleType::Int16;
    return format;
}

void BluealsaReceiver::setSink(Sink sink)
{
    std::lock_guard<std::mutex> lock(sinkMutex_);
    sink_ = std::move(sink);
}

void BluealsaReceiver::setName(const std::string& name)
{
    {
        std::lock_guard<std::mutex> lock(nameMutex_);
        name_ = name;
    }
    nameChanged_.notify_all();
}

void BluealsaReceiver::watchRemoteVolume(bool on)
{
    volumeWatched_.store(on);
    if (!on)
    {
        volumeWanted_.store(-1);
        volumeMoved_.store(-1);
    }
}

void BluealsaReceiver::setRemoteVolume(double position)
{
    const double clamped = position < 0.0 ? 0.0 : position > 1.0 ? 1.0 : position;
    volumeWanted_.store(static_cast<int>(std::lround(clamped * kMaxRemoteVolume)));
}

bool BluealsaReceiver::takeRemoteVolume(double& position)
{
    const int level = volumeMoved_.exchange(-1);
    if (level < 0)
        return false;
    position = static_cast<double>(level) / kMaxRemoteVolume;
    return true;
}

// While watched, a few times a second: what was asked is written to the phone,
// and a level other than the last written or read is the phone's user moving
// its slider. Reopened after any failure (bluez-alsa restarted).
void BluealsaReceiver::runVolume()
{
    snd_ctl_t* ctl = nullptr;
    int seen = -1;
    const auto close = [&ctl, &seen] {
        if (ctl != nullptr)
            snd_ctl_close(ctl);
        ctl = nullptr;
        seen = -1;
    };
    snd_ctl_event_t* event = nullptr;
    snd_ctl_event_alloca(&event);
    snd_ctl_elem_id_t* id = nullptr;
    snd_ctl_elem_id_alloca(&id);
    snd_ctl_elem_value_t* value = nullptr;
    snd_ctl_elem_value_alloca(&value);
    while (!stop_.load())
    {
        std::this_thread::sleep_for(std::chrono::milliseconds(250));
        if (!volumeWatched_.load())
        {
            close();
            continue;
        }
        if (ctl == nullptr)
        {
            if (snd_ctl_open(&ctl, kCtlName, SND_CTL_NONBLOCK) < 0)
            {
                ctl = nullptr;
                continue;
            }
            snd_ctl_subscribe_events(ctl, 1);
        }
        // bluez-alsa's changes arrive as events; reading them updates the
        // plugin's elements and values.
        int result = 0;
        while ((result = snd_ctl_read(ctl, event)) > 0)
        {
        }
        unsigned channels = 0;
        if ((result < 0 && result != -EAGAIN) || !findPhoneVolume(ctl, id, channels))
        {
            if (result < 0 && result != -EAGAIN)
                close();
            seen = -1;
            continue;
        }
        snd_ctl_elem_value_set_id(value, id);
        const int wanted = volumeWanted_.exchange(-1);
        if (wanted >= 0)
        {
            for (unsigned channel = 0; channel < channels; ++channel)
                snd_ctl_elem_value_set_integer(value, channel, wanted);
            if (snd_ctl_elem_write(ctl, value) < 0)
            {
                volumeWanted_.store(wanted); // tried again on the reopened control
                close();
                continue;
            }
            seen = wanted;
            continue;
        }
        if (snd_ctl_elem_read(ctl, value) < 0)
        {
            close();
            continue;
        }
        const int level = static_cast<int>(snd_ctl_elem_value_get_integer(value, 0));
        if (seen >= 0 && level != seen)
            volumeMoved_.store(level);
        seen = level;
    }
    close();
}

void BluealsaReceiver::runNames()
{
    std::unique_lock<std::mutex> lock(nameMutex_);
    while (!stop_.load())
    {
        lock.unlock();
        applyName();
        lock.lock();
        // A new name wakes it; a failed one is retried (applyName's interval).
        nameChanged_.wait_for(lock, std::chrono::seconds(1), [this] {
            return stop_.load() || (name_ != appliedName_ && std::chrono::steady_clock::now() >= nextNameAttempt_);
        });
    }
}

// The image's helper sets BlueZ's adapter alias. Retried every few seconds,
// because bluetoothd comes up after the client. Name thread only.
void BluealsaReceiver::applyName()
{
    std::string wanted;
    {
        std::lock_guard<std::mutex> lock(nameMutex_);
        wanted = name_;
    }
    const auto now = std::chrono::steady_clock::now();
    if (wanted.empty() || wanted == appliedName_ || now < nextNameAttempt_)
        return;
    nextNameAttempt_ = now + std::chrono::seconds(5);
    char* const arguments[] = {const_cast<char*>(kHelper), const_cast<char*>("alias"),
                               const_cast<char*>(wanted.c_str()), nullptr};
    pid_t child = 0;
    int status = 0;
    if (::posix_spawn(&child, kHelper, nullptr, nullptr, arguments, environ) == 0 &&
        ::waitpid(child, &status, 0) == child && WIFEXITED(status) && WEXITSTATUS(status) == 0)
    {
        appliedName_ = wanted;
        MULTIROOM_INFO("bluetooth: name \"%s\"", wanted.c_str());
    }
}

void BluealsaReceiver::run()
{
    const auto pause = [this](int seconds) {
        for (int i = 0; i < seconds * 10 && !stop_.load(); ++i)
            std::this_thread::sleep_for(std::chrono::milliseconds(100));
    };
    std::vector<int16_t> buffer;
    // The links an open last failed on, how often, and when to try again: a
    // phone's stream appears seconds after its link; headphones never have one.
    std::string failedLinks;
    int failures = 0;
    auto retryAt = std::chrono::steady_clock::now();
    while (!stop_.load())
    {
        const std::string present = links();
        if (present.empty() ||
            (present == failedLinks && std::chrono::steady_clock::now() < retryAt))
        {
            pause(1);
            continue;
        }
        snd_pcm_t* pcm = nullptr;
        int result = snd_pcm_open(&pcm, kPcmName, SND_PCM_STREAM_CAPTURE, 0);
        if (result < 0)
        {
            // Not (yet) a phone stream: retried, not reported.
            failures = present == failedLinks ? failures + 1 : 1;
            failedLinks = present;
            retryAt = std::chrono::steady_clock::now() +
                      std::chrono::seconds(failures < 6 ? 2 : 60);
            continue;
        }
        failedLinks.clear();
        unsigned rate = 0;
        snd_pcm_uframes_t period = 0;
        // A capture PCM starts on its first read, but the loop below waits for
        // data before reading: start it explicitly.
        if (!configure(pcm, rate, period) || snd_pcm_start(pcm) < 0)
        {
            MULTIROOM_WARN("bluetooth: the A2DP stream could not be configured");
            snd_pcm_close(pcm);
            pause(2);
            continue;
        }
        MULTIROOM_INFO("bluetooth: A2DP receiver ready at %u Hz", rate);
        sampleRate_.store(rate, std::memory_order_relaxed);
        buffer.resize(static_cast<size_t>(period) * 2);

        while (!stop_.load())
        {
            // A source that pauses sends nothing; the wait times out, and the
            // owner sees receivedFrames() stand still.
            result = snd_pcm_wait(pcm, 200);
            if (result == 0)
            {
                if (links().empty())
                    break;
                continue;
            }
            snd_pcm_sframes_t frames = result < 0 ? result : snd_pcm_readi(pcm, buffer.data(), period);
            if (frames == -EAGAIN)
                continue;
            if (frames < 0)
            {
                // A disconnect or codec change ends this PCM; reopen.
                if (snd_pcm_recover(pcm, static_cast<int>(frames), 1) < 0 || snd_pcm_start(pcm) < 0)
                    break;
                continue;
            }
            received_.fetch_add(static_cast<uint32_t>(frames), std::memory_order_relaxed);
            std::lock_guard<std::mutex> lock(sinkMutex_);
            if (sink_)
                sink_(buffer.data(), static_cast<uint32_t>(frames));
        }
        snd_pcm_close(pcm);
        sampleRate_.store(0, std::memory_order_relaxed);
        MULTIROOM_INFO("bluetooth: A2DP receiver closed");
    }
}

} // namespace multiroom
