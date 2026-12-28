#include "bluetooth/BluetoothReceiver.h"

#if defined(__linux__) && !defined(ESP_PLATFORM)
#include "bluetooth/linux/BluealsaReceiver.h"
#elif defined(ESP_PLATFORM)
#include "sdkconfig.h"
#if CONFIG_BT_A2DP_ENABLE
#include "bluetooth/esp32/BluedroidReceiver.h"
#endif
#endif

namespace multiroom {

IBluetoothReceiver::~IBluetoothReceiver() = default;

std::unique_ptr<IBluetoothReceiver> createPlatformBluetoothReceiver()
{
#if defined(__linux__) && !defined(ESP_PLATFORM)
    return std::unique_ptr<IBluetoothReceiver>(new BluealsaReceiver());
#elif defined(ESP_PLATFORM) && CONFIG_BT_A2DP_ENABLE
    return std::unique_ptr<IBluetoothReceiver>(new BluedroidReceiver());
#else
    return nullptr;
#endif
}

} // namespace multiroom
