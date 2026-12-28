#include "audio/esp32/Es8311.h"

#include "util/Logger.h"

#include "driver/gpio.h"
#include "driver/i2c_master.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "sdkconfig.h"

#include <mutex>

namespace multiroom {
namespace es8311 {
namespace {

// The CE pin picks one of the two.
const uint16_t kAddresses[] = {0x18, 0x19};
const uint32_t kI2cSpeedHz = 100000;
const int kI2cTimeoutMs = 50;

const uint8_t kReset = 0x00;
const uint8_t kClock1 = 0x01; // clock gates and the MCLK source
const uint8_t kClock2 = 0x02; // MCLK pre-divider and multiplier
const uint8_t kClock3 = 0x03; // ADC oversampling
const uint8_t kClock4 = 0x04; // DAC oversampling
const uint8_t kClock5 = 0x05; // ADC and DAC clock dividers
const uint8_t kClock6 = 0x06; // BCLK divider
const uint8_t kClock7 = 0x07; // LRCK divider, high and low
const uint8_t kClock8 = 0x08;
const uint8_t kSerialIn = 0x09;
const uint8_t kAnalogPower = 0x0D;
const uint8_t kAdcPower = 0x0E;
const uint8_t kDacPower = 0x12;
const uint8_t kOutputDrive = 0x13;
const uint8_t kDacMute = 0x31;
const uint8_t kDacVolume = 0x32;
const uint8_t kDacEqualizer = 0x37;

const uint8_t kMuted = 0x60;
const uint8_t kZeroDb = 0xBF;

std::mutex g_mutex;
bool g_probed = false;
Detection g_detection = Detection::Absent;
i2c_master_bus_handle_t g_bus = nullptr;
i2c_master_dev_handle_t g_device = nullptr;
bool g_running = false;
uint8_t g_attenuation = 0;
bool g_muted = false;
// False once a write while running failed: the DAC may not hold the settings
// above until a later write of all of them succeeds.
bool g_applied = true;

bool write(uint8_t reg, uint8_t value)
{
    const uint8_t bytes[2] = {reg, value};
    return i2c_master_transmit(g_device, bytes, sizeof(bytes), kI2cTimeoutMs) == ESP_OK;
}

bool writeVolume()
{
    return write(kDacVolume, static_cast<uint8_t>(kZeroDb - g_attenuation)) &&
           write(kDacMute, g_muted ? kMuted : 0x00);
}

void setAmplifier(bool on)
{
#if CONFIG_MULTIROOM_CODEC_PA_GPIO >= 0
    const gpio_num_t pin = static_cast<gpio_num_t>(CONFIG_MULTIROOM_CODEC_PA_GPIO);
    static bool configured = false;
    if (!configured)
    {
        gpio_reset_pin(pin);
        gpio_set_level(pin, 0);
        gpio_set_direction(pin, GPIO_MODE_OUTPUT);
        configured = true;
    }
    gpio_set_level(pin, on ? 1 : 0);
#else
    (void)on;
#endif
}

} // namespace

Detection detect()
{
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_probed)
        return g_detection;
    g_probed = true;

    i2c_master_bus_config_t config = {};
    config.i2c_port = I2C_NUM_0;
    config.sda_io_num = static_cast<gpio_num_t>(CONFIG_MULTIROOM_CODEC_I2C_SDA);
    config.scl_io_num = static_cast<gpio_num_t>(CONFIG_MULTIROOM_CODEC_I2C_SCL);
    config.clk_source = I2C_CLK_SRC_DEFAULT;
    config.glitch_ignore_cnt = 7;
    config.flags.enable_internal_pullup = true;
    const esp_err_t result = i2c_new_master_bus(&config, &g_bus);
    if (result != ESP_OK)
    {
        MULTIROOM_WARN("es8311: cannot open the I2C bus: %s", esp_err_to_name(result));
        g_bus = nullptr;
        return g_detection;
    }

    for (uint16_t address : kAddresses)
    {
        if (i2c_master_probe(g_bus, address, kI2cTimeoutMs) != ESP_OK)
            continue;
        i2c_device_config_t device = {};
        device.dev_addr_length = I2C_ADDR_BIT_LEN_7;
        device.device_address = address;
        device.scl_speed_hz = kI2cSpeedHz;
        if (i2c_master_bus_add_device(g_bus, &device, &g_device) == ESP_OK)
            g_detection = Detection::Present;
        else
            MULTIROOM_WARN("es8311: found, but cannot be added to the I2C bus");
        break;
    }
    return g_detection;
}

bool start(const AudioFormat& format, bool codecIsClockMaster, std::string& error)
{
    if (detect() != Detection::Present)
    {
        error = "no ES8311 codec on the I2C bus";
        return false;
    }
    if (codecIsClockMaster)
    {
        error = "the ES8311 plays only with the ESP32 as I2S master";
        return false;
    }

    // Word length in bits 4:2, Philips framing; bit 7 clear: the left slot.
    uint8_t wordLength = 0;
    switch (format.sampleType)
    {
    case AudioFormat::SampleType::Int16:
        wordLength = 0x0C;
        break;
    case AudioFormat::SampleType::Int32:
    case AudioFormat::SampleType::Int24In32:
        wordLength = 0x10;
        break;
    default:
        error = std::string("the ES8311 path does not play ") + sampleTypeName(format.sampleType);
        return false;
    }

    // I2sBackend gives 256 fs up to 48 kHz and 128 fs above it; the chip
    // doubles the latter, so its internal clock is 256 fs at every rate.
    const uint8_t multiplier = format.sampleRate > 48000 ? 0x08 : 0x00;

    std::lock_guard<std::mutex> lock(g_mutex);
    g_running = false;
    setAmplifier(false);
    bool ok = write(kReset, 0x1F);
    vTaskDelay(pdMS_TO_TICKS(20));
    ok = ok && write(kReset, 0x00);
    ok = ok && write(kDacMute, kMuted);
    ok = ok && write(kReset, 0x80); // power on, I2S slave
    ok = ok && write(kClock1, 0x3F);
    ok = ok && write(kClock2, multiplier);
    ok = ok && write(kClock3, 0x10);
    ok = ok && write(kClock4, 0x10);
    ok = ok && write(kClock5, 0x00);
    ok = ok && write(kClock6, 0x03);
    ok = ok && write(kClock7, 0x00);
    ok = ok && write(kClock8, 0xFF);
    ok = ok && write(kSerialIn, wordLength);
    ok = ok && write(kAnalogPower, 0x01);
    ok = ok && write(kAdcPower, 0x02);
    ok = ok && write(kDacPower, 0x00);
    ok = ok && write(kOutputDrive, 0x10);
    ok = ok && write(kDacEqualizer, 0x08); // bypassed
    ok = ok && write(kDacVolume, static_cast<uint8_t>(kZeroDb - g_attenuation));
    if (!ok)
    {
        write(kDacMute, kMuted);
        error = "es8311: an I2C register write failed";
        return false;
    }
    return true;
}

bool enableOutput(std::string& error)
{
    std::lock_guard<std::mutex> lock(g_mutex);
    // The opening hook may have changed the room's volume since start().
    if (g_device == nullptr || !writeVolume())
    {
        error = "es8311: cannot enable the DAC output";
        return false;
    }
    g_applied = true;
    g_running = true;
    setAmplifier(true);
    return true;
}

void stop()
{
    std::lock_guard<std::mutex> lock(g_mutex);
    if (g_device == nullptr)
        return;
    g_running = false;
    setAmplifier(false);
    write(kDacMute, kMuted);
    write(kDacPower, 0x02);
    write(kAdcPower, 0xFF);
    write(kAnalogPower, 0xFA);
}

bool setVolume(uint8_t attenuation, bool muted)
{
    if (detect() != Detection::Present)
        return false;

    std::lock_guard<std::mutex> lock(g_mutex);
    g_attenuation = attenuation < kMaxAttenuation ? attenuation : kMaxAttenuation;
    g_muted = muted;
    // Stopped or preparing, the DAC stays muted; enableOutput() writes both.
    if (!g_running)
        return true;
    g_applied = writeVolume();
    return g_applied;
}

bool volume(uint8_t& attenuation, bool& muted)
{
    std::lock_guard<std::mutex> lock(g_mutex);
    attenuation = g_attenuation;
    muted = g_muted;
    return !g_running || g_applied;
}

} // namespace es8311
} // namespace multiroom
