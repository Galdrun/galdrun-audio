#include "bluetooth/esp32/BluedroidReceiver.h"

#include "util/Logger.h"

#include "esp_a2dp_api.h"
#include "esp_avrc_api.h"
#include "esp_bt.h"
#include "esp_bt_device.h"
#include "esp_bt_main.h"
#include "esp_gap_bt_api.h"
#include "esp_heap_caps.h"
#include "esp_timer.h"
#include "freertos/FreeRTOS.h"
#include "freertos/idf_additions.h"
#include "freertos/stream_buffer.h"
#include "nvs.h"

#include <algorithm>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <vector>

namespace multiroom {
namespace {

const int kMaxRemoteVolume = 127;
const int64_t kPairingUs = 120LL * 1000000LL;
const uint32_t kMonoBlockFrames = 256;

// The stack's callbacks carry no context, and there is one radio.
std::atomic<bool> g_running{false};
std::atomic<bool> g_connected{false};
std::atomic<uint32_t> g_received{0};
std::atomic<uint32_t> g_sampleRate{0};
std::atomic<bool> g_mono{false};
std::mutex g_sinkMutex;
IBluetoothReceiver::Sink g_sink;

// The phone's volume, 0..127 as AVRCP has it.
std::mutex g_volumeMutex;
int g_volume = kMaxRemoteVolume / 2;
int g_volumeMoved = -1;        // the phone's user set it
bool g_volumeWatched = false;
bool g_volumeNotify = false;   // the phone waits for a change

std::mutex g_pairingMutex;
esp_timer_handle_t g_pairingTimer = nullptr;
std::atomic<int64_t> g_pairingUntilUs{0}; // 0: closed
// Paired before now, so allowed to connect with the window closed.
std::vector<std::string> g_bonded;

// --- headphone mode: this side is the A2DP source

enum class Role
{
    None, // between the two
    Sink,
    Source
};

enum class Media
{
    Idle,
    Checking,
    Ready,
    Starting,
    Streaming,
    Stopping
};

struct Found
{
    std::string address;
    std::string name;
    int rssi = -999;
    int rank = 0; // 2: headphones or a speaker, 1: other audio
};

const int64_t kSecondUs = 1000000;
const int64_t kReconnectUs = 10 * kSecondUs;
const int64_t kConnectTimeoutUs = 30 * kSecondUs;
const int64_t kMediaTimeoutUs = 5 * kSecondUs;
// The codec may be configured again right after the connection.
const int64_t kMediaDelayUs = kSecondUs;
// A track change closes the output for a moment.
const int64_t kSuspendAfterUs = 5 * kSecondUs;
const uint8_t kInquiryLength = 16; // x 1.28 s
const int64_t kScanUs = 21 * kSecondUs;

// What the link has queued before its next 30 ms tick, and at most.
const size_t kOutputFrameBytes = 4;
const size_t kPrimeBytes = bluetooth_esp32::kOutputRate * 60 / 1000 * kOutputFrameBytes;
const size_t kRingBytes = bluetooth_esp32::kOutputRate * 120 / 1000 * kOutputFrameBytes;
const uint32_t kLinkLatencyMs = 90;             // the ring, the tick and the stack's queue
const uint32_t kDefaultHeadphoneLatencyMs = 150; // when they report none

std::atomic<Role> g_role{Role::None};
std::atomic<Role> g_startingRole{Role::None}; // the one an init asked for last
std::atomic<bool> g_roleBusy{false};       // an init or deinit is under way
std::atomic<int64_t> g_roleAtUs{0};         // the next step, or its timeout
std::atomic<bool> g_headphonesOn{false};
std::atomic<bool> g_headphonesConnected{false};
std::atomic<bool> g_headphonesConnecting{false};
std::atomic<Media> g_media{Media::Idle};
std::atomic<int64_t> g_mediaAtUs{0};       // the next step, or its timeout
std::atomic<int64_t> g_connectAtUs{0};     // the next attempt, or its timeout
std::atomic<bool> g_outputRunning{false};
std::atomic<int64_t> g_outputStoppedUs{0};
std::atomic<uint32_t> g_headphoneLatencyMs{kDefaultHeadphoneLatencyMs};
std::atomic<int> g_maxBitpool{0};          // 0: what the headphones ask for
std::atomic<int64_t> g_scanUntilUs{0};     // 0: not scanning
// Main loop only.
bool g_outputChanged = false;
bool g_openPairingAsSink = false;
bool g_playToNearest = false;

std::mutex g_headphonesMutex; // the next four
std::string g_headphones;     // raw address, empty: none yet
std::string g_headphonesName;
std::string g_phone;          // raw address of the connected phone
std::vector<Found> g_found;

StreamBufferHandle_t g_ring = nullptr;
std::atomic<bool> g_ringStale{false};
bool g_ringPrimed = false; // the source task's

std::string addressText(const uint8_t* address)
{
    return std::string(reinterpret_cast<const char*>(address), ESP_BD_ADDR_LEN);
}

uint8_t* rawAddress(std::string& address)
{
    return reinterpret_cast<uint8_t*>(&address[0]);
}

std::string printable(const std::string& address)
{
    char text[18] = "";
    if (address.size() == ESP_BD_ADDR_LEN)
    {
        const uint8_t* a = reinterpret_cast<const uint8_t*>(address.data());
        std::snprintf(text, sizeof(text), "%02X:%02X:%02X:%02X:%02X:%02X", a[0], a[1], a[2], a[3],
                      a[4], a[5]);
    }
    return text;
}

bool parseAddress(const std::string& text, std::string& out)
{
    unsigned a[ESP_BD_ADDR_LEN];
    char rest = 0;
    if (text.size() != 17 || std::sscanf(text.c_str(), "%2x:%2x:%2x:%2x:%2x:%2x%c", &a[0], &a[1],
                                         &a[2], &a[3], &a[4], &a[5], &rest) != 6)
        return false;
    out.clear();
    for (unsigned byte : a)
        out.push_back(static_cast<char>(byte));
    return true;
}

std::string headphonesAddress()
{
    std::lock_guard<std::mutex> lock(g_headphonesMutex);
    return g_headphones;
}

const char* const kNvsNamespace = "galdrun_bt";

std::string readSetting(nvs_handle_t nvs, const char* key)
{
    char text[128] = "";
    size_t size = sizeof(text);
    return nvs_get_str(nvs, key, text, &size) == ESP_OK ? text : "";
}

// Read before the first scan for outputs, which is before the stack runs.
void loadSettings()
{
    static std::once_flag once;
    std::call_once(once, [] {
        nvs_handle_t nvs = 0;
        if (nvs_open(kNvsNamespace, NVS_READONLY, &nvs) != ESP_OK)
            return; // never written
        std::lock_guard<std::mutex> lock(g_headphonesMutex);
        const bool known = parseAddress(readSetting(nvs, "address"), g_headphones);
        g_headphonesName = readSetting(nvs, "name");
        g_headphonesOn.store(known && readSetting(nvs, "mode") == "headphones");
        g_maxBitpool.store(std::atoi(readSetting(nvs, "bitpool").c_str()));
        nvs_close(nvs);
    });
}

void saveSettings()
{
    nvs_handle_t nvs = 0;
    esp_err_t result = nvs_open(kNvsNamespace, NVS_READWRITE, &nvs);
    if (result == ESP_OK)
    {
        std::lock_guard<std::mutex> lock(g_headphonesMutex);
        const std::pair<const char*, std::string> values[] = {
            {"address", printable(g_headphones)},
            {"name", g_headphonesName.substr(0, 100)},
            {"mode", g_headphonesOn.load() ? "headphones" : "phones"},
            {"bitpool", std::to_string(g_maxBitpool.load())}};
        for (const auto& value : values)
            if (result == ESP_OK)
                result = nvs_set_str(nvs, value.first, value.second.c_str());
        if (result == ESP_OK)
            result = nvs_commit(nvs);
        nvs_close(nvs);
    }
    if (result != ESP_OK)
        MULTIROOM_WARN("bluetooth: cannot save the headphones: %s", esp_err_to_name(result));
}

void onFound(esp_bt_gap_cb_param_t* param)
{
    Found found;
    found.address = addressText(param->disc_res.bda);
    uint32_t cod = 0;
    for (int i = 0; i < param->disc_res.num_prop; ++i)
    {
        const esp_bt_gap_dev_prop_t& prop = param->disc_res.prop[i];
        uint8_t* bytes = static_cast<uint8_t*>(prop.val);
        if (prop.type == ESP_BT_GAP_DEV_PROP_COD)
            std::memcpy(&cod, bytes, sizeof(cod));
        else if (prop.type == ESP_BT_GAP_DEV_PROP_RSSI)
            found.rssi = *static_cast<int8_t*>(prop.val);
        else if (prop.type == ESP_BT_GAP_DEV_PROP_BDNAME)
            found.name.assign(static_cast<char*>(prop.val),
                              strnlen(static_cast<char*>(prop.val), prop.len));
        else if (prop.type == ESP_BT_GAP_DEV_PROP_EIR)
        {
            uint8_t length = 0;
            uint8_t* name = esp_bt_gap_resolve_eir_data(bytes, ESP_BT_EIR_TYPE_CMPL_LOCAL_NAME, &length);
            if (name == nullptr)
                name = esp_bt_gap_resolve_eir_data(bytes, ESP_BT_EIR_TYPE_SHORT_LOCAL_NAME, &length);
            if (name != nullptr)
                found.name.assign(reinterpret_cast<char*>(name), length);
        }
    }
    std::lock_guard<std::mutex> lock(g_headphonesMutex);
    const auto known = std::find_if(g_found.begin(), g_found.end(), [&](const Found& other) {
        return other.address == found.address;
    });
    // The name may come in a result of its own, without the class.
    if (known != g_found.end())
    {
        if (!found.name.empty())
            known->name = found.name;
        if (found.rssi != -999)
            known->rssi = found.rssi;
        return;
    }
    if (!esp_bt_gap_is_valid_cod(cod))
        return;
    const uint32_t minor = esp_bt_gap_get_cod_minor_dev(cod);
    if (esp_bt_gap_get_cod_major_dev(cod) == ESP_BT_COD_MAJOR_DEV_AV)
        // Headset, hands-free, loudspeaker, headphones, portable audio.
        found.rank = minor == 1 || minor == 2 || (minor >= 5 && minor <= 7) ? 2 : 1;
    else if (esp_bt_gap_get_cod_srvc(cod) & ESP_BT_COD_SRVC_RENDERING)
        found.rank = 1;
    else
        return;
    g_found.push_back(found);
}

// The source task's: decoded PCM for the next SBC frames.
int32_t onOutputData(uint8_t* data, int32_t size)
{
    if (data == nullptr || size <= 0)
        return 0;
    const size_t bytes = static_cast<size_t>(size);
    const auto discard = [&](size_t left) {
        while (left > 0)
        {
            const size_t got = xStreamBufferReceive(g_ring, data, std::min(left, bytes), 0);
            if (got == 0)
                break;
            left -= got;
        }
    };
    size_t queued = xStreamBufferBytesAvailable(g_ring);
    if (g_ringStale.exchange(false))
    {
        discard(queued);
        queued = 0;
        g_ringPrimed = false;
    }
    if (!g_ringPrimed && queued >= kPrimeBytes)
    {
        discard((queued - kPrimeBytes) / kOutputFrameBytes * kOutputFrameBytes);
        queued = kPrimeBytes;
        g_ringPrimed = true;
    }
    if (g_ringPrimed && queued >= bytes)
        xStreamBufferReceive(g_ring, data, bytes, 0);
    else
    {
        std::memset(data, 0, bytes);
        g_ringPrimed = false;
    }
    return size;
}

void mediaStep(Media next, int64_t delayUs)
{
    g_mediaAtUs.store(esp_timer_get_time() + delayUs);
    g_media.store(next);
}

// The headphones' bitpool limit, for a link that shares the radio with Wi-Fi.
void limitBitpool(const esp_a2d_cb_param_t* param)
{
    const auto& caps = param->a2d_report_snk_codec_caps_stat;
    const int limit = g_maxBitpool.load();
    if (limit == 0 || caps.mcc.type != ESP_A2D_MCT_SBC)
        return;
    const auto& can = caps.mcc.cie.sbc_info;
    if (!(can.samp_freq & ESP_A2D_SBC_CIE_SF_44K) ||
        !(can.ch_mode & ESP_A2D_SBC_CIE_CH_MODE_JOINT_STEREO) || limit < can.min_bitpool)
        return;
    esp_a2d_mcc_t want = {};
    want.type = ESP_A2D_MCT_SBC;
    want.cie.sbc_info.samp_freq = ESP_A2D_SBC_CIE_SF_44K;
    want.cie.sbc_info.ch_mode = ESP_A2D_SBC_CIE_CH_MODE_JOINT_STEREO;
    want.cie.sbc_info.block_len = ESP_A2D_SBC_CIE_BLOCK_LEN_16;
    want.cie.sbc_info.num_subbands = ESP_A2D_SBC_CIE_NUM_SUBBANDS_8;
    want.cie.sbc_info.alloc_mthd = ESP_A2D_SBC_CIE_ALLOC_MTHD_LOUDNESS;
    want.cie.sbc_info.min_bitpool = can.min_bitpool;
    want.cie.sbc_info.max_bitpool = std::min<int>(limit, can.max_bitpool);
    esp_a2d_source_set_pref_mcc(caps.conn_hdl, &want);
}

// The stack's events in the source role.
void onSource(esp_a2d_cb_event_t event, esp_a2d_cb_param_t* param)
{
    const int64_t nowUs = esp_timer_get_time();
    if (event == ESP_A2D_CONNECTION_STATE_EVT)
    {
        std::string peer = addressText(param->conn_stat.remote_bda);
        if (param->conn_stat.state == ESP_A2D_CONNECTION_STATE_CONNECTED)
        {
            if (peer != headphonesAddress())
            {
                esp_a2d_source_disconnect(rawAddress(peer));
                return;
            }
            g_headphoneLatencyMs.store(kDefaultHeadphoneLatencyMs);
            mediaStep(Media::Idle, kMediaDelayUs);
            g_headphonesConnecting.store(false);
            g_headphonesConnected.store(true);
            MULTIROOM_INFO("bluetooth: headphones connected");
        }
        else if (param->conn_stat.state == ESP_A2D_CONNECTION_STATE_DISCONNECTED)
        {
            g_media.store(Media::Idle);
            g_connectAtUs.store(nowUs + kReconnectUs);
            g_headphonesConnecting.store(false);
            if (g_headphonesConnected.exchange(false))
                MULTIROOM_INFO("bluetooth: headphones disconnected");
        }
    }
    else if (event == ESP_A2D_MEDIA_CTRL_ACK_EVT)
    {
        const bool done = param->media_ctrl_stat.status == ESP_A2D_MEDIA_CTRL_ACK_SUCCESS;
        if (param->media_ctrl_stat.cmd == ESP_A2D_MEDIA_CTRL_CHECK_SRC_RDY)
            mediaStep(done ? Media::Ready : Media::Idle, done ? 0 : kSecondUs);
        else if (param->media_ctrl_stat.cmd == ESP_A2D_MEDIA_CTRL_START)
        {
            if (done)
            {
                g_ringStale.store(true);
                MULTIROOM_INFO("bluetooth: playing to the headphones");
            }
            mediaStep(done ? Media::Streaming : Media::Idle, kSecondUs);
        }
        else if (param->media_ctrl_stat.cmd == ESP_A2D_MEDIA_CTRL_SUSPEND)
            mediaStep(Media::Idle, kSecondUs);
    }
    else if (event == ESP_A2D_AUDIO_STATE_EVT &&
             param->audio_stat.state == ESP_A2D_AUDIO_STATE_SUSPEND &&
             g_media.load() == Media::Streaming)
        mediaStep(Media::Idle, kSecondUs); // by the headphones
    else if (event == ESP_A2D_REPORT_SNK_DELAY_VALUE_EVT)
        g_headphoneLatencyMs.store(param->a2d_report_delay_value_stat.delay_value / 10);
    else if (event == ESP_A2D_REPORT_SNK_CODEC_CAPS_EVT)
        limitBitpool(param);
}

void readBonded()
{
    int count = esp_bt_gap_get_bond_device_num();
    std::vector<uint8_t> list(static_cast<size_t>(std::max(count, 1)) * ESP_BD_ADDR_LEN);
    if (count <= 0 || esp_bt_gap_get_bond_device_list(
                          &count, reinterpret_cast<esp_bd_addr_t*>(list.data())) != ESP_OK)
        count = 0;
    g_bonded.clear();
    for (int i = 0; i < count; ++i)
        g_bonded.push_back(addressText(list.data() + i * ESP_BD_ADDR_LEN));
}

void closePairing()
{
    std::lock_guard<std::mutex> lock(g_pairingMutex);
    if (g_pairingUntilUs.exchange(0) == 0)
        return;
    esp_timer_stop(g_pairingTimer);
    esp_bt_gap_set_scan_mode(ESP_BT_CONNECTABLE, ESP_BT_NON_DISCOVERABLE);
    MULTIROOM_INFO("bluetooth: pairing closed");
}

void onGap(esp_bt_gap_cb_event_t event, esp_bt_gap_cb_param_t* param)
{
    if (event == ESP_BT_GAP_AUTH_CMPL_EVT)
    {
        if (param->auth_cmpl.stat != ESP_BT_STATUS_SUCCESS)
        {
            MULTIROOM_WARN("bluetooth: pairing failed (%d)", static_cast<int>(param->auth_cmpl.stat));
            return;
        }
        // Without a display the stack accepts any phone that knows the
        // address, discoverable or not: undo it for one that is not known.
        const std::string address = addressText(param->auth_cmpl.bda);
        const bool ours = g_headphonesOn.load() && address == headphonesAddress();
        std::lock_guard<std::mutex> lock(g_pairingMutex);
        if (std::find(g_bonded.begin(), g_bonded.end(), address) != g_bonded.end())
            return;
        if (g_pairingUntilUs.load() == 0 && !ours)
        {
            MULTIROOM_WARN("bluetooth: refused a new device: pairing is closed");
            esp_bt_gap_remove_bond_device(param->auth_cmpl.bda);
            return;
        }
        g_bonded.push_back(address);
        MULTIROOM_INFO("bluetooth: paired with \"%s\"",
                       reinterpret_cast<const char*>(param->auth_cmpl.device_name));
    }
    else if (event == ESP_BT_GAP_CFM_REQ_EVT)
    {
        const bool ours =
            g_headphonesOn.load() && addressText(param->cfm_req.bda) == headphonesAddress();
        esp_bt_gap_ssp_confirm_reply(param->cfm_req.bda, ours || g_pairingUntilUs.load() != 0);
    }
    else if (event == ESP_BT_GAP_PIN_REQ_EVT)
    {
        // Headphones from before Secure Simple Pairing.
        esp_bt_pin_code_t pin = {'0', '0', '0', '0'};
        const bool ours =
            g_headphonesOn.load() && addressText(param->pin_req.bda) == headphonesAddress();
        esp_bt_gap_pin_reply(param->pin_req.bda, ours, 4, pin);
    }
    else if (event == ESP_BT_GAP_DISC_RES_EVT)
        onFound(param);
    else if (event == ESP_BT_GAP_DISC_STATE_CHANGED_EVT &&
             param->disc_st_chg.state == ESP_BT_GAP_DISCOVERY_STOPPED)
        g_scanUntilUs.store(0);
}

uint32_t sbcRate(uint8_t frequency)
{
    if (frequency & ESP_A2D_SBC_CIE_SF_48K)
        return 48000;
    if (frequency & ESP_A2D_SBC_CIE_SF_44K)
        return 44100;
    if (frequency & ESP_A2D_SBC_CIE_SF_32K)
        return 32000;
    return 16000;
}

void onA2dp(esp_a2d_cb_event_t event, esp_a2d_cb_param_t* param)
{
    if (event == ESP_A2D_PROF_STATE_EVT)
    {
        g_role.store(param->a2d_prof_stat.init_state == ESP_A2D_INIT_SUCCESS ? g_startingRole.load()
                                                                             : Role::None);
        if (param->a2d_prof_stat.init_state == ESP_A2D_INIT_SUCCESS ||
            param->a2d_prof_stat.init_state == ESP_A2D_DEINIT_SUCCESS)
            g_roleAtUs.store(0);
        g_roleBusy.store(false);
        return;
    }
    if (g_role.load() == Role::Source)
    {
        onSource(event, param);
        return;
    }
    if (event == ESP_A2D_CONNECTION_STATE_EVT)
    {
        if (param->conn_stat.state == ESP_A2D_CONNECTION_STATE_CONNECTED)
        {
            {
                std::lock_guard<std::mutex> lock(g_headphonesMutex);
                g_phone = addressText(param->conn_stat.remote_bda);
            }
            g_connected.store(true);
            MULTIROOM_INFO("bluetooth: phone connected");
            closePairing();
        }
        else if (param->conn_stat.state == ESP_A2D_CONNECTION_STATE_DISCONNECTED)
        {
            if (g_connected.exchange(false))
                MULTIROOM_INFO("bluetooth: phone disconnected");
            g_sampleRate.store(0);
        }
    }
    else if (event == ESP_A2D_AUDIO_CFG_EVT && param->audio_cfg.mcc.type == ESP_A2D_MCT_SBC)
    {
        const auto& sbc = param->audio_cfg.mcc.cie.sbc_info;
        const uint32_t rate = sbcRate(sbc.samp_freq);
        g_mono.store((sbc.ch_mode & ESP_A2D_SBC_CIE_CH_MODE_MONO) != 0);
        g_sampleRate.store(rate);
        MULTIROOM_INFO("bluetooth: A2DP stream at %u Hz", static_cast<unsigned>(rate));
    }
}

void deliver(const int16_t* frames, uint32_t count)
{
    g_received.fetch_add(count, std::memory_order_relaxed);
    if (g_sink)
        g_sink(frames, count);
}

// The stack's A2DP task, with decoded 16-bit PCM.
void onAudio(const uint8_t* data, uint32_t size)
{
    std::lock_guard<std::mutex> lock(g_sinkMutex);
    const int16_t* samples = reinterpret_cast<const int16_t*>(data);
    if (!g_mono.load(std::memory_order_relaxed))
    {
        deliver(samples, size / 4);
        return;
    }
    int16_t stereo[kMonoBlockFrames * 2];
    for (uint32_t left = size / 2; left > 0;)
    {
        const uint32_t count = std::min(left, kMonoBlockFrames);
        for (uint32_t i = 0; i < count; ++i)
            stereo[2 * i] = stereo[2 * i + 1] = samples[i];
        deliver(stereo, count);
        samples += count;
        left -= count;
    }
}

void respondVolume(int level, esp_avrc_rn_rsp_t kind)
{
    esp_avrc_rn_param_t value = {};
    value.volume = static_cast<uint8_t>(level);
    esp_avrc_tg_send_rn_rsp(ESP_AVRC_RN_VOLUME_CHANGE, kind, &value);
}

void onAvrcTarget(esp_avrc_tg_cb_event_t event, esp_avrc_tg_cb_param_t* param)
{
    std::lock_guard<std::mutex> lock(g_volumeMutex);
    if (event == ESP_AVRC_TG_SET_ABSOLUTE_VOLUME_CMD_EVT)
    {
        g_volume = param->set_abs_vol.volume & 0x7F;
        if (g_volumeWatched)
            g_volumeMoved = g_volume;
    }
    else if (event == ESP_AVRC_TG_REGISTER_NOTIFICATION_EVT &&
             param->reg_ntf.event_id == ESP_AVRC_RN_VOLUME_CHANGE)
    {
        g_volumeNotify = true;
        respondVolume(g_volume, ESP_AVRC_RN_RSP_INTERIM);
    }
    else if (event == ESP_AVRC_TG_CONNECTION_STATE_EVT && !param->conn_stat.connected)
        g_volumeNotify = false;
}

void onAvrcController(esp_avrc_ct_cb_event_t, esp_avrc_ct_cb_param_t*) {}

bool check(esp_err_t result, const char* what, std::string& error)
{
    if (result == ESP_OK)
        return true;
    error = std::string(what) + ": " + esp_err_to_name(result);
    return false;
}

// The role the mode asks for, while none is up. PROF_STATE_EVT says when it is.
bool startRole(std::string& error)
{
    g_roleBusy.store(true);
    g_roleAtUs = esp_timer_get_time() + kMediaTimeoutUs;
    g_startingRole.store(g_headphonesOn.load() ? Role::Source : Role::Sink);
    if (g_startingRole.load() == Role::Source)
    {
        if (g_ring == nullptr)
            g_ring = xStreamBufferCreateWithCaps(kRingBytes, 1, MALLOC_CAP_SPIRAM);
        if (g_ring == nullptr)
        {
            error = "no memory for the headphones' buffer";
            return false;
        }
        return check(esp_a2d_source_init(), "a2dp source", error) &&
               check(esp_a2d_source_register_data_callback(&onOutputData), "a2dp data", error);
    }
    return check(esp_a2d_sink_init(), "a2dp sink", error) &&
           check(esp_a2d_sink_register_data_callback(&onAudio), "a2dp data", error);
}

// One step from the role that is up to the one the mode asks for.
void changeRole(int64_t nowUs)
{
    if (nowUs < g_roleAtUs)
        return;
    g_roleAtUs = nowUs + 2 * kSecondUs; // a step that got no answer is repeated
    std::string error;
    const Role role = g_role.load();
    if (role == Role::None)
    {
        if (!startRole(error))
            MULTIROOM_WARN("bluetooth: %s", error.c_str());
        return;
    }
    std::string peer;
    if (role == Role::Source)
        peer = headphonesAddress();
    else
    {
        std::lock_guard<std::mutex> lock(g_headphonesMutex);
        peer = g_phone;
    }
    if (role == Role::Source && (g_headphonesConnected.load() || g_headphonesConnecting.load()))
        esp_a2d_source_disconnect(rawAddress(peer));
    else if (role == Role::Sink && g_connected.load())
        esp_a2d_sink_disconnect(rawAddress(peer));
    else
    {
        g_roleBusy.store(true);
        g_roleAtUs = nowUs + kMediaTimeoutUs;
        check(role == Role::Source ? esp_a2d_source_deinit() : esp_a2d_sink_deinit(), "a2dp deinit",
              error);
        if (!error.empty())
            MULTIROOM_WARN("bluetooth: %s", error.c_str());
        return;
    }
    g_roleAtUs = nowUs + kSecondUs / 2; // looks again whether it is gone
}

void pollHeadphones(int64_t nowUs)
{
    if (!g_headphonesConnected.load())
    {
        if (nowUs < g_connectAtUs.load() || g_scanUntilUs.load() != 0)
            return;
        std::string address = headphonesAddress();
        g_connectAtUs.store(nowUs + kConnectTimeoutUs);
        g_headphonesConnecting.store(esp_a2d_source_connect(rawAddress(address)) == ESP_OK);
        return;
    }
    const bool wanted = g_outputRunning.load();
    const Media media = g_media.load();
    if (nowUs < g_mediaAtUs.load())
        return;
    if (media == Media::Idle && wanted)
    {
        mediaStep(Media::Checking, kMediaTimeoutUs);
        esp_a2d_media_ctrl(ESP_A2D_MEDIA_CTRL_CHECK_SRC_RDY);
    }
    else if (media == Media::Ready)
    {
        mediaStep(Media::Starting, kMediaTimeoutUs);
        esp_a2d_media_ctrl(ESP_A2D_MEDIA_CTRL_START);
    }
    else if (media == Media::Streaming)
    {
        if (wanted || nowUs - g_outputStoppedUs.load() < kSuspendAfterUs)
            return;
        mediaStep(Media::Stopping, kMediaTimeoutUs);
        esp_a2d_media_ctrl(ESP_A2D_MEDIA_CTRL_SUSPEND);
    }
    else if (media != Media::Idle)
        g_media.store(Media::Idle); // no answer in time
}

bool startScan(std::string& error)
{
    if (g_scanUntilUs.load() != 0)
        return true;
    {
        std::lock_guard<std::mutex> lock(g_headphonesMutex);
        g_found.clear();
    }
    if (!check(esp_bt_gap_start_discovery(ESP_BT_INQ_MODE_GENERAL_INQUIRY, kInquiryLength, 0),
               "scan", error))
        return false;
    g_scanUntilUs.store(esp_timer_get_time() + kScanUs);
    return true;
}

void headphonesOn(const Found& device)
{
    std::string previous = headphonesAddress();
    if (g_role.load() == Role::Source && g_headphonesConnected.load() && previous != device.address)
        esp_a2d_source_disconnect(rawAddress(previous));
    {
        std::lock_guard<std::mutex> lock(g_headphonesMutex);
        g_headphones = device.address;
        g_headphonesName = device.name.empty() ? printable(device.address) : device.name;
    }
    closePairing();
    g_openPairingAsSink = false;
    if (g_scanUntilUs.load() != 0)
        esp_bt_gap_cancel_discovery();
    g_connectAtUs.store(0);
    g_headphonesOn.store(true);
    g_outputChanged = true;
    g_roleAtUs = 0;
    saveSettings();
    MULTIROOM_INFO("bluetooth: headphone mode with \"%s\"", bluetooth_esp32::headphonesName().c_str());
}

} // namespace

BluedroidReceiver::~BluedroidReceiver()
{
    stop();
}

bool BluedroidReceiver::start(std::string& error)
{
    if (g_running.load())
        return true;
    loadSettings();
// The macro leaves the fields of the other radio mode to their zero.
#pragma GCC diagnostic push
#pragma GCC diagnostic ignored "-Wmissing-field-initializers"
    esp_bt_controller_config_t controller = BT_CONTROLLER_INIT_CONFIG_DEFAULT();
#pragma GCC diagnostic pop
    esp_bluedroid_config_t host = BT_BLUEDROID_INIT_CONFIG_DEFAULT();
    if (!check(esp_bt_controller_init(&controller), "controller init", error) ||
        !check(esp_bt_controller_enable(ESP_BT_MODE_CLASSIC_BT), "controller enable", error) ||
        !check(esp_bluedroid_init_with_cfg(&host), "host init", error) ||
        !check(esp_bluedroid_enable(), "host enable", error))
        return false;

    esp_bt_io_cap_t none = ESP_BT_IO_CAP_NONE;
    esp_avrc_rn_evt_cap_mask_t events = {};
    esp_avrc_rn_evt_bit_mask_operation(ESP_AVRC_BIT_MASK_OP_SET, &events, ESP_AVRC_RN_VOLUME_CHANGE);
    esp_bt_cod_t loudspeaker = {};
    loudspeaker.major = ESP_BT_COD_MAJOR_DEV_AV;
    loudspeaker.minor = 0x05;
    loudspeaker.service = ESP_BT_COD_SRVC_RENDERING | ESP_BT_COD_SRVC_AUDIO;
    esp_timer_create_args_t timer = {};
    timer.callback = [](void*) { closePairing(); };
    timer.name = "bt_pairing";
    // AVRCP before A2DP: the stack wants it that way round.
    if (!check(esp_bt_gap_register_callback(&onGap), "gap", error) ||
        !check(esp_bt_gap_set_security_param(ESP_BT_SP_IOCAP_MODE, &none, sizeof(uint8_t)),
               "security", error) ||
        !check(esp_avrc_ct_register_callback(&onAvrcController), "avrcp controller", error) ||
        !check(esp_avrc_ct_init(), "avrcp controller", error) ||
        !check(esp_avrc_tg_register_callback(&onAvrcTarget), "avrcp target", error) ||
        !check(esp_avrc_tg_init(), "avrcp target", error) ||
        !check(esp_avrc_tg_set_rn_evt_cap(&events), "avrcp volume", error) ||
        !check(esp_a2d_register_callback(&onA2dp), "a2dp", error) ||
        !startRole(error) ||
        !check(esp_bt_gap_set_cod(loudspeaker, ESP_BT_INIT_COD), "device class", error) ||
        !check(esp_timer_create(&timer, &g_pairingTimer), "pairing timer", error) ||
        !check(esp_bt_gap_set_scan_mode(ESP_BT_CONNECTABLE, ESP_BT_NON_DISCOVERABLE), "scan mode",
               error))
        return false;
    {
        std::lock_guard<std::mutex> lock(g_pairingMutex);
        readBonded();
        MULTIROOM_INFO("bluetooth: receiver ready, %u paired device(s)",
                       static_cast<unsigned>(g_bonded.size()));
    }
    g_running.store(true);
    return true;
}

void BluedroidReceiver::stop()
{
    setSink(Sink());
    if (!g_running.exchange(false))
        return;
    closePairing();
    esp_timer_delete(g_pairingTimer);
    g_pairingTimer = nullptr;
    g_role.store(Role::None);
    g_connected.store(false);
    g_headphonesConnected.store(false);
    g_headphonesConnecting.store(false);
    g_media.store(Media::Idle);
    esp_bluedroid_disable();
    esp_bluedroid_deinit();
    esp_bt_controller_disable();
    esp_bt_controller_deinit();
}

uint32_t BluedroidReceiver::receivedFrames() const
{
    return g_received.load(std::memory_order_relaxed);
}

AudioFormat BluedroidReceiver::format() const
{
    AudioFormat format;
    format.sampleRate = g_sampleRate.load(std::memory_order_relaxed);
    format.channels = format.sampleRate != 0 ? 2 : 0;
    format.sampleType = AudioFormat::SampleType::Int16;
    return format;
}

void BluedroidReceiver::setSink(Sink sink)
{
    std::lock_guard<std::mutex> lock(g_sinkMutex);
    g_sink = std::move(sink);
}

void BluedroidReceiver::setName(const std::string& name)
{
    const esp_err_t result = esp_bt_gap_set_device_name(name.c_str());
    if (result == ESP_OK)
        MULTIROOM_INFO("bluetooth: name \"%s\"", name.c_str());
    else
        MULTIROOM_WARN("bluetooth: cannot set the name: %s", esp_err_to_name(result));
}

void BluedroidReceiver::watchRemoteVolume(bool on)
{
    std::lock_guard<std::mutex> lock(g_volumeMutex);
    g_volumeWatched = on;
    g_volumeMoved = -1;
}

void BluedroidReceiver::setRemoteVolume(double position)
{
    const int level =
        static_cast<int>(std::lround(std::clamp(position, 0.0, 1.0) * kMaxRemoteVolume));
    std::lock_guard<std::mutex> lock(g_volumeMutex);
    if (level == g_volume)
        return;
    g_volume = level;
    // One notification per registration; the phone registers again after it and
    // is then told the level of that moment.
    if (g_volumeNotify)
    {
        g_volumeNotify = false;
        respondVolume(level, ESP_AVRC_RN_RSP_CHANGED);
    }
}

bool BluedroidReceiver::takeRemoteVolume(double& position)
{
    std::lock_guard<std::mutex> lock(g_volumeMutex);
    if (g_volumeMoved < 0)
        return false;
    position = static_cast<double>(g_volumeMoved) / kMaxRemoteVolume;
    g_volumeMoved = -1;
    return true;
}

namespace bluetooth_esp32 {

bool running()
{
    return g_running.load();
}

bool pairing()
{
    return g_pairingUntilUs.load() != 0 || g_openPairingAsSink;
}

bool connected()
{
    return g_connected.load();
}

bool setPairing(bool open, std::string& error)
{
    if (!g_running.load())
    {
        error = "Bluetooth is not running";
        return false;
    }
    if (!open)
    {
        g_openPairingAsSink = false;
        closePairing();
        return true;
    }
    g_playToNearest = false;
    stopHeadphones();
    if (g_role.load() != Role::Sink)
    {
        g_openPairingAsSink = true; // poll() opens it once phones can play here
        return true;
    }
    std::lock_guard<std::mutex> lock(g_pairingMutex);
    esp_timer_stop(g_pairingTimer);
    if (!check(esp_bt_gap_set_scan_mode(ESP_BT_CONNECTABLE, ESP_BT_GENERAL_DISCOVERABLE),
               "discoverable", error) ||
        !check(esp_timer_start_once(g_pairingTimer, kPairingUs), "pairing timer", error))
        return false;
    g_pairingUntilUs.store(esp_timer_get_time() + kPairingUs);
    MULTIROOM_INFO("bluetooth: pairing open for %d s", static_cast<int>(kPairingUs / 1000000));
    return true;
}

bool scanning()
{
    return g_scanUntilUs.load() != 0;
}

bool poll()
{
    if (!g_running.load())
        return false;
    const int64_t nowUs = esp_timer_get_time();
    const Role wanted = g_headphonesOn.load() ? Role::Source : Role::Sink;
    const Role role = g_role.load();
    if (g_roleBusy.load())
    {
        if (nowUs >= g_roleAtUs)
            g_roleBusy.store(false); // no answer: try again
    }
    else if (role != wanted)
        changeRole(nowUs);
    else if (role == Role::Source)
        pollHeadphones(nowUs);
    else if (g_openPairingAsSink)
    {
        g_openPairingAsSink = false;
        std::string error;
        if (!setPairing(true, error))
            MULTIROOM_WARN("bluetooth: %s", error.c_str());
    }

    if (g_scanUntilUs.load() != 0 && nowUs >= g_scanUntilUs.load())
        g_scanUntilUs.store(0);
    if (g_playToNearest && g_scanUntilUs.load() == 0)
    {
        g_playToNearest = false;
        Found best;
        {
            std::lock_guard<std::mutex> lock(g_headphonesMutex);
            for (const Found& found : g_found)
                if (found.rank > best.rank || (found.rank == best.rank && found.rssi > best.rssi))
                    best = found;
        }
        if (best.rank > 0)
            headphonesOn(best);
        else
            MULTIROOM_WARN("bluetooth: no headphones found");
    }
    const bool changed = g_outputChanged;
    g_outputChanged = false;
    return changed;
}

bool playTo(const std::string& address, std::string& error)
{
    Found device;
    if (!parseAddress(address, device.address))
    {
        error = "not a Bluetooth address";
        return false;
    }
    if (!g_running.load())
    {
        error = "Bluetooth is not running";
        return false;
    }
    {
        std::lock_guard<std::mutex> lock(g_headphonesMutex);
        for (const Found& found : g_found)
            if (found.address == device.address)
                device = found;
        if (device.name.empty() && device.address == g_headphones)
            device.name = g_headphonesName;
    }
    headphonesOn(device);
    return true;
}

bool toggleHeadphones(std::string& error)
{
    if (!g_running.load())
    {
        error = "Bluetooth is not running";
        return false;
    }
    if (g_headphonesOn.load() || g_playToNearest)
    {
        stopHeadphones();
        return true;
    }
    const std::string last = headphonesAddress();
    if (!last.empty())
        return playTo(printable(last), error);
    g_playToNearest = startScan(error);
    return g_playToNearest;
}

void stopHeadphones()
{
    if (g_playToNearest)
    {
        g_playToNearest = false;
        esp_bt_gap_cancel_discovery();
    }
    if (!g_headphonesOn.exchange(false))
        return;
    g_outputChanged = true;
    g_roleAtUs = 0;
    saveSettings();
    MULTIROOM_INFO("bluetooth: headphone mode off");
}

bool scan(std::string& error)
{
    if (g_running.load())
        return startScan(error);
    error = "Bluetooth is not running";
    return false;
}

// The bitpools of bluez-alsa's qualities on the appliances.
bool setQuality(const std::string& quality, std::string& error)
{
    const int bitpool = quality == "medium" ? 35 : quality == "low" ? 29 : 0;
    if (bitpool == g_maxBitpool.exchange(bitpool))
        return true;
    saveSettings();
    // Settled with the connection.
    std::string address = headphonesAddress();
    if (g_role.load() == Role::Source && g_headphonesConnected.load())
        return check(esp_a2d_source_disconnect(rawAddress(address)), "disconnect", error);
    return true;
}

bool headphoneMode()
{
    loadSettings();
    return g_headphonesOn.load();
}

bool headphonesConnected()
{
    return g_headphonesConnected.load();
}

std::string headphonesName()
{
    std::lock_guard<std::mutex> lock(g_headphonesMutex);
    return g_headphonesName;
}

void setOutputRunning(bool running)
{
    g_outputStoppedUs.store(esp_timer_get_time());
    g_outputRunning.store(running);
}

void feed(const int16_t* frames, uint32_t count)
{
    const size_t bytes = count * kOutputFrameBytes;
    if (g_media.load(std::memory_order_relaxed) == Media::Streaming &&
        xStreamBufferSpacesAvailable(g_ring) >= bytes)
        xStreamBufferSend(g_ring, frames, bytes, 0);
}

uint32_t outputLatencyMs()
{
    return kLinkLatencyMs + g_headphoneLatencyMs.load();
}

json::Value status()
{
    json::Value out = json::Value::makeObject();
    const int64_t until = g_pairingUntilUs.load();
    const int64_t left = until != 0 ? until - esp_timer_get_time() : 0;
    out["pairing"] = json::Value(pairing());
    out["pairingSeconds"] = json::Value(left > 0 ? left / 1000000 : int64_t(0));
    out["connected"] = json::Value(connected());
    out["exclusive"] = json::Value(true);
    const int64_t scanUntil = g_scanUntilUs.load();
    const int64_t scanLeft = scanUntil != 0 ? scanUntil - esp_timer_get_time() : 0;
    out["scanning"] = json::Value(scanUntil != 0);
    out["scanSeconds"] = json::Value(scanLeft > 0 ? scanLeft / kSecondUs : int64_t(0));
    const int bitpool = g_maxBitpool.load();
    out["quality"] = json::Value(bitpool == 0 ? "high" : bitpool == 35 ? "medium" : "low");
    out["busy"] = json::Value(g_role.load() != (g_headphonesOn.load() ? Role::Source : Role::Sink));

    std::lock_guard<std::mutex> lock(g_headphonesMutex);
    out["headphones"] = json::Value();
    if (g_headphonesOn.load())
    {
        json::Value headphones = json::Value::makeObject();
        headphones["address"] = json::Value(printable(g_headphones));
        headphones["name"] = json::Value(g_headphonesName);
        headphones["playing"] = json::Value(g_headphonesConnected.load());
        out["headphones"] = headphones;
    }
    std::vector<Found> found = g_found;
    std::sort(found.begin(), found.end(), [](const Found& a, const Found& b) {
        return a.rank != b.rank ? a.rank > b.rank : a.rssi > b.rssi;
    });
    out["devices"] = json::Value::makeArray();
    for (const Found& device : found)
    {
        json::Value entry = json::Value::makeObject();
        entry["address"] = json::Value(printable(device.address));
        entry["name"] = json::Value(device.name.empty() ? printable(device.address) : device.name);
        if (device.rssi != -999)
            entry["rssi"] = json::Value(static_cast<int64_t>(device.rssi));
        out["devices"].pushBack(entry);
    }
    return out;
}

} // namespace bluetooth_esp32
} // namespace multiroom
