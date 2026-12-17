#pragma once

// IBluetoothReceiver on bluez-alsa: reads the A2DP sink's capture PCM through
// its ALSA plugin, with bluez-alsa's software volume off, and the phone's
// absolute volume through its control plugin ("bluealsa"). BlueZ, pairing and bluez-alsa itself are run by the image
// (Connector 3: board/connector3/ram/galdrun-bluetooth), not by the client.

#include "bluetooth/BluetoothReceiver.h"

#include <atomic>
#include <chrono>
#include <condition_variable>
#include <mutex>
#include <thread>

namespace multiroom {

class BluealsaReceiver final : public IBluetoothReceiver
{
public:
    BluealsaReceiver() = default;
    ~BluealsaReceiver() override;

    bool start(std::string& error) override;
    void stop() override;
    uint32_t receivedFrames() const override;
    AudioFormat format() const override;
    void setSink(Sink sink) override;
    void setName(const std::string& name) override;
    void watchRemoteVolume(bool on) override;
    void setRemoteVolume(double position) override;
    bool takeRemoteVolume(double& position) override;

private:
    void run();
    // Its own thread: the helper may take a while, and the capture loop has
    // no idle moments while a phone streams.
    void runNames();
    void applyName();
    // Its own thread: the control plugin's calls go to bluez-alsa over D-Bus.
    void runVolume();

    std::thread thread_;
    std::thread nameThread_;
    std::thread volumeThread_;
    std::atomic<bool> stop_{false};
    std::atomic<uint32_t> received_{0};
    std::atomic<uint32_t> sampleRate_{0};
    std::mutex sinkMutex_;
    Sink sink_;
    std::mutex nameMutex_;
    std::condition_variable nameChanged_;
    std::string name_;        // wanted, under nameMutex_
    std::string appliedName_; // name thread only
    std::chrono::steady_clock::time_point nextNameAttempt_;
    // The phone's volume, 0..127 as AVRCP has it; -1 for none.
    std::atomic<bool> volumeWatched_{false};
    std::atomic<int> volumeWanted_{-1}; // to set on the phone
    std::atomic<int> volumeMoved_{-1};  // the phone's user set it
};

} // namespace multiroom
