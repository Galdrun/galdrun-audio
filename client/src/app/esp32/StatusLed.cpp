#include "app/esp32/StatusLed.h"

#include "app/ClientCommandHandler.h"
#include "bluetooth/esp32/BluedroidReceiver.h"
#include "matp/Session.h"
#include "net/ServerConnection.h"
#include "util/Logger.h"

#include "driver/rmt_encoder.h"
#include "driver/rmt_tx.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/task.h"
#include "sdkconfig.h"

#include <atomic>
#include <cstring>
#include <string>

namespace multiroom {
namespace status_led {
namespace {

// Full brightness is painful at arm's length: 100 % is this much of 255.
const unsigned kFullLevel = 64;
const uint32_t kTickMs = 50;
// A failure shows once it has lasted: a reconnect or a track change passes
// through states that look like one.
const int64_t kErrorHoldUs = 5000000;
const uint32_t kResolutionHz = 10000000; // 0.1 us per tick

struct Colour
{
    uint8_t red;
    uint8_t green;
    uint8_t blue;
};

const Colour kDark = {0, 0, 0};
const Colour kWhite = {160, 160, 160};
const Colour kYellow = {255, 140, 0};
const Colour kMagenta = {255, 0, 160};
const Colour kGreen = {0, 255, 0};
const Colour kRed = {255, 0, 0};
const Colour kBlue = {0, 0, 255};

std::atomic<State> g_state{State::Boot};
std::atomic<bool> g_off{false};
std::atomic<unsigned> g_brightness{100};
rmt_channel_handle_t g_channel = nullptr;
rmt_encoder_handle_t g_encoder = nullptr;

Colour colourAt(State state, uint32_t ms)
{
#if CONFIG_BT_A2DP_ENABLE
    // Over every state but a failure and the setup page: pairing is asked for
    // by somebody standing in front of the board.
    if (state != State::Error && state != State::Setup)
    {
        if (bluetooth_esp32::pairing() || bluetooth_esp32::scanning())
            return ms % 1000 < 500 ? kBlue : kDark;
        if (state != State::Off && bluetooth_esp32::connected())
            return kBlue;
        if (state != State::Off && bluetooth_esp32::headphonesConnected())
            return ms % 4000 < 3000 ? kBlue : kDark;
    }
#endif
    switch (state)
    {
    case State::Boot:
        return ms % 1000 < 500 ? kWhite : kDark;
    case State::Connecting:
        return ms % 1000 < 500 ? kYellow : kDark;
    case State::Setup:
        return ms % 2000 < 200 || (ms % 2000 >= 400 && ms % 2000 < 600) ? kMagenta : kDark;
    case State::Ready:
        return kGreen;
    case State::Error:
        return ms % 400 < 200 ? kRed : kDark;
    case State::Off:
        break;
    }
    return kDark;
}

void show(const Colour& colour)
{
    const unsigned level = g_brightness.load() * kFullLevel / 100;
    const auto scaled = [level](uint8_t value) {
        const unsigned out = value * level / 255;
        return static_cast<uint8_t>(value != 0 && out == 0 ? 1 : out);
    };
    // The driver sends from this buffer, so it outlives the call.
    static uint8_t grb[3];
    const uint8_t next[3] = {scaled(colour.green), scaled(colour.red), scaled(colour.blue)};
    static bool sent = false;
    if (sent && std::memcmp(grb, next, sizeof(grb)) == 0)
        return;
    std::memcpy(grb, next, sizeof(grb));
    rmt_transmit_config_t config = {};
    sent = rmt_transmit(g_channel, g_encoder, grb, sizeof(grb), &config) == ESP_OK &&
           rmt_tx_wait_all_done(g_channel, 100) == ESP_OK;
}

void run(void*)
{
    State state = g_state.load();
    int64_t sinceUs = esp_timer_get_time();
    while (true)
    {
        const int64_t nowUs = esp_timer_get_time();
        if (g_state.load() != state)
        {
            state = g_state.load();
            sinceUs = nowUs;
        }
        show(g_off.load() ? kDark : colourAt(state, static_cast<uint32_t>((nowUs - sinceUs) / 1000)));
        vTaskDelay(pdMS_TO_TICKS(kTickMs));
    }
}

State stateOf(const ClientRuntime& runtime)
{
    if (runtime.session == nullptr || runtime.server == nullptr)
        return State::Error;
    const std::string power = runtime.session->powerState();
    if (power == "standby" || power == "standbyManual")
        return State::Off;
    const ServerConnectionState connection = runtime.server->state();
    // Not Setup, as on the Connector 2: here that means the board's own access
    // point is open, while this board is on the network, waiting for a server.
    if (connection == ServerConnectionState::NotConfigured)
        return State::Connecting;
    const matp::SessionState session = runtime.session->state();
    if (!runtime.deviceSelected || !runtime.formatSelected ||
        session == matp::SessionState::Failed ||
        runtime.playbackState == PlaybackState::Recovering)
        return State::Error;
    return connection == ServerConnectionState::Connected &&
                   session == matp::SessionState::Established
               ? State::Ready
               : State::Connecting;
}

} // namespace

void start()
{
    rmt_tx_channel_config_t channel = {};
    channel.gpio_num = static_cast<gpio_num_t>(CONFIG_MULTIROOM_STATUS_LED_GPIO);
    channel.clk_src = RMT_CLK_SRC_DEFAULT;
    channel.resolution_hz = kResolutionHz;
    channel.mem_block_symbols = SOC_RMT_MEM_WORDS_PER_CHANNEL;
    channel.trans_queue_depth = 1;
    // WS2812: a 0 is 0.3 us high and 0.9 us low, a 1 the reverse; the pause
    // until the next colour is the latch.
    rmt_bytes_encoder_config_t bytes = {};
    bytes.bit0.duration0 = 3;
    bytes.bit0.level0 = 1;
    bytes.bit0.duration1 = 9;
    bytes.bit0.level1 = 0;
    bytes.bit1.duration0 = 9;
    bytes.bit1.level0 = 1;
    bytes.bit1.duration1 = 3;
    bytes.bit1.level1 = 0;
    bytes.flags.msb_first = 1;
    if (rmt_new_tx_channel(&channel, &g_channel) != ESP_OK ||
        rmt_new_bytes_encoder(&bytes, &g_encoder) != ESP_OK || rmt_enable(g_channel) != ESP_OK ||
        xTaskCreatePinnedToCore(&run, "status_led", 3072, nullptr, 1, nullptr, 0) != pdPASS)
        MULTIROOM_WARN("the status LED cannot be driven");
}

void set(State state)
{
    g_state.store(state);
}

void setPreferences(bool off, unsigned brightnessPercent)
{
    g_off.store(off);
    g_brightness.store(brightnessPercent);
}

void update(const ClientRuntime& runtime)
{
    static int64_t failedSinceUs = 0;
    if (runtime.config != nullptr)
        setPreferences(runtime.config->ledsOff, runtime.config->ledBrightness);
    const State state = stateOf(runtime);
    if (state != State::Error)
        failedSinceUs = 0;
    else
    {
        const int64_t nowUs = esp_timer_get_time();
        if (failedSinceUs == 0)
            failedSinceUs = nowUs;
        if (nowUs - failedSinceUs < kErrorHoldUs)
            return;
    }
    set(state);
}

} // namespace status_led
} // namespace multiroom
