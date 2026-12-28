#pragma once

// IBluetoothReceiver on ESP-IDF's Bluedroid: an A2DP sink (SBC) and the phone's
// absolute volume (AVRCP target). Only for chips with Classic Bluetooth and the
// RAM for it (ESP32-S31).
//
// Bluedroid runs one A2DP role at a time, so the board either lets phones play
// here or plays to headphones (A2DP source; audio/esp32/A2dpBackend.h): turning
// one on turns the other off. The choice is kept in NVS.
//
// Paired phones may connect at any time; new ones only while the pairing
// window is open, as on the Linux appliances (galdrun-bluetooth).

#include "bluetooth/BluetoothReceiver.h"
#include "util/Json.h"

#include <atomic>
#include <cstdint>
#include <mutex>
#include <string>

namespace multiroom {

class BluedroidReceiver final : public IBluetoothReceiver
{
public:
    ~BluedroidReceiver() override;

    bool start(std::string& error) override;
    void stop() override;
    uint32_t receivedFrames() const override;
    AudioFormat format() const override;
    void setSink(Sink sink) override;
    void setName(const std::string& name) override;
    void watchRemoteVolume(bool on) override;
    void setRemoteVolume(double position) override;
    bool takeRemoteVolume(double& position) override;
};

namespace bluetooth_esp32 {

// The stack is up. False before BluetoothPlayback started it, or if it failed.
bool running();
bool pairing();   // the window is open
bool connected(); // a phone is connected
bool scanning();  // looking for headphones

// Everything below, and poll(), on the main loop's thread only.

// Opening ends headphone mode.
bool setPairing(bool open, std::string& error);

// Drives the change between the roles and the headphones' connection. True
// when headphone mode went on or off, so the outputs have to be scanned again.
bool poll();

// Headphone mode with this device; ends the phones' connection.
bool playTo(const std::string& address, std::string& error);
// Headphone mode off, or on with the last device, else the nearest one found.
bool toggleHeadphones(std::string& error);
void stopHeadphones();
bool scan(std::string& error);
bool setQuality(const std::string& quality, std::string& error);

// As bluetooth_settings::status() on the appliances, plus "exclusive": phones
// and headphones not at once, and the headphones are this room's own output.
json::Value status();

// For A2dpBackend, from any thread. Headphone mode is on, connected or not:
bool headphoneMode();
bool headphonesConnected();
std::string headphonesName();
const uint32_t kOutputRate = 44100; // stereo, 16 bit
// The room is playing: the link streams only then.
void setOutputRunning(bool running);
// Queues frames for the link; dropped while it is not streaming.
void feed(const int16_t* frames, uint32_t count);
// From feed() to the ear, as far as the headphones report it.
uint32_t outputLatencyMs();

} // namespace bluetooth_esp32
} // namespace multiroom
