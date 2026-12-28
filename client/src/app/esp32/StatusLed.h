#pragma once

// A board's one RGB status LED (WS2812, CONFIG_MULTIROOM_STATUS_LED_GPIO), with
// the appliances' states and timings (board/connector2/status-leds.cpp). They
// have two LEDs plus one for Bluetooth; here the colour tells them apart:
//
//   Booting                        white, slow pulse
//   Waiting for network or server  yellow, slow blink
//   Setup required                 magenta, double blink
//   Connected                      green
//   Failure                        red, fast blink
//   Bluetooth pairing              blue, slow blink
//   Phone connected                blue
//   Standby, or LEDs switched off  off
//
// client.json's ledsOff and ledBrightness apply.

namespace multiroom {

struct ClientRuntime;

namespace status_led {

enum class State
{
    Boot,
    Connecting,
    Setup,
    Ready,
    Error,
    Off
};

// First thing after the reset; shows Boot.
void start();
void set(State state);
void setPreferences(bool off, unsigned brightnessPercent);
// From the client's main loop: the state the runtime is in.
void update(const ClientRuntime& runtime);

} // namespace status_led
} // namespace multiroom
