


# Testbench


## Client
| Device               | OS          | Soundcard                      | Chip        | API     | HPP | BTP | Tested | Notes                           
| -------------------- | ----------- | ------------------------------ | ----------- | ------- | --- | --- |------- | -------
| RPI 1 Model B 1.2    | DietPi      | [USB] DAC                      | KT0210      | ALSA    | N   |     | Yes    | Common
| RPI 1 Model B 1.2    | DietPi      | [I2S] InnoMaker HiFi DAC       | PCM5122     | ALSA    | N   |     | Yes    | Custom Firmware
| RPI 3 Model A        | DietPi      | [PWM] Headphone Jack           | BMC2835     | ALSA    | N   |     | Yes    | Custom Firmware
| ESP32-S31 (Protoype) | freeRTOS    | [I2S] InnoMaker HiFi DAC       | PCM5122     | IDF-I2S |     |     |        |
| ESP32-S31 Core Board | freeRTOS    | [I2S] Onboard                  | ???????     | IDF-I2S | Y   | Y   | Yes    |
| ESP32-A1S-Audio-Kit  | freeRTOS    | [I2S] DAC                      | ES8388      | IDF-I2S |     |     | Yes    | WLAN Bottleneck / Max. 96khz with 24bit on good conditions
| Raumfeld Connector 1 | linux       | [I2S] DAC                      | CS4270      | ALSA    |     |     | Yes    | Custom firmware 
| Raumfeld Connector 2 | linux       | [I2S] DAC                      | CS4271      | ALSA    | USB | USB | Yes    | Custom firmware 
| Raumfeld Streamer    | linux       | [I2S] DAC                      | CS4271      | ALSA    | Y   | Y   | Yes    | Custom firmware 
| Native PC x64        | Windows 11  | [Buetooth] Jabra Evolve 75     |             | WASAPI  | N   |     | Yes    |
| Native PC x64        | Windows 11  | [USB] DAC Behringer UMC202HD   | CS4272      | WASAPI  | N   |     | Yes    |
| Native PC X64        | WSL-Ubuntu  | [Buetooth] Jabra Evolve 75     |             | ALSA    | N   |     | Yes    |

HPP = Headphone pairable (~170ms)
BTP = BT Audio pairable

## Server / ServerCore



## Featured Devices
| Device               | PWR Control |   | PWR DEEP | PWR STAND | PWR PLAY  | DAC Control | Client Web | Bitperfect | WLAN       | LAN | Line In | HW Drift | Install | BUTTONS                   | Type 
| -------------------- | ----------- | - | -------- | --------- | --------- | ---------   | ---------- | ---------- | ---------- | --- | ------- | -------- | ------- | ------------------------- | ------------------
| Raumfeld Connector 1 | FULL        |   | ~?.? W   | ~?.? W    | ~?.? W    | ALSA/I2S    | Yes        | Yes        | Yes        | Yes | No      | Yes      | USB img | Power / Setup / Reset     | Custom Firmware
| Raumfeld Connector 2 | FULL        |   | ~0.6 W   | ~2.0 W    | ~2.4 W    | ALSA/I2S    | Yes        | Yes        | Yes        | Yes | No      | Yes      | USB img | Power / Setup / Reset     | Custom Firmware
| Raumfeld Streamer    | FULL        |   | ~1.9 W   | ~2.7 W    | ~3.4 W    | ALSA/I2S    | Yes        | Yes        | Yes        | Yes | No      | Yes      | USB img | Vol+ / Vol- / Play / Next / Prev / 1 to 3 / Multipurpose | Custom Firmware
| RPI 1 Model B 1.2    | NO          |   |          |           |           | ALSA/I2S    | Yes        | Yes        | Yes (USB)  | Yes | No      | Depends  | USB con | Depends                   | Custom Firmware
| RPI 3 Model A        | NO          |   |          |           |           | ALSA/I2S    | Yes        | Yes        | Yes        | Yes | No      | Depends  | USB con | Depends                   | Custom Firmware


## In Research List
| *** Raumfeld Connector 1
| Raumfeld One S
| Sonos Connect ZP90 
| Sonos Connect ZP120



# Tested Setups [Client]


