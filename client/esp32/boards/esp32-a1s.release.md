## This image

For an ESP32-A1S Audio Kit (4 or 8 MB flash). It plays the rooms the server
sends through the on-board ES8388 codec or an external I2S DAC.

Not possible with this image:

- **No Bluetooth.** Phones cannot play on the board, and it cannot play to
  Bluetooth headphones or speakers. The ESP32 has Classic Bluetooth, but its
  internal RAM does not hold the Bluetooth stack next to Wi-Fi and the audio
  output reliably (tried on hardware). The Raumfeld Connector 3 client has
  Bluetooth.
- Up to about 96 kHz / 24 bit, depending on the Wi-Fi; stereo only.
