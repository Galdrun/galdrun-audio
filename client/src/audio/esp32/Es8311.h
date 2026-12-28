#pragma once

#include "audio/AudioFormat.h"

#include <cstdint>
#include <string>

namespace multiroom {
namespace es8311 {

// The ES8311 codec on Espressif's ESP32-S31-Function-CoreBoard-1, driven over
// I2C: one DAC with a class D amplifier behind it. The same interface as
// es8388 (Es8388.h), which says what each call promises; I2sBackend is built
// for one of the two (CONFIG_MULTIROOM_CODEC_ES8311).
//
// Mono: the DAC plays the left slot, so I2sBackend mixes both channels into it.
// Playback only, and only as I2S slave of the ESP32.

enum class Detection
{
    Present,
    Absent
};

Detection detect();
bool start(const AudioFormat& format, bool codecIsClockMaster, std::string& error);
bool enableOutput(std::string& error);
void stop();

// 0 dB down to -95.5 dB in 0.5 dB steps.
const uint8_t kMaxAttenuation = 191;
bool setVolume(uint8_t attenuation, bool muted);
bool volume(uint8_t& attenuation, bool& muted);

} // namespace es8311
} // namespace multiroom
