## This image

For an ESP32-S31-Function-CoreBoard-1. It plays the rooms the server sends
through the on-board ES8311 codec (mono: both channels mixed) or an external
I2S DAC (stereo), or on Bluetooth headphones or a Bluetooth speaker chosen on
the settings page, and phones can play to it over Bluetooth. Holding BOOT for
two seconds makes it visible for pairing for two minutes, and holding it again
ends that; the RGB LED blinks blue meanwhile.

Not possible with this image:

- **Phones and headphones at once.** Allowing pairing ends headphone mode, and
  choosing headphones disconnects the phone.
- The on-board codec does not follow an external I2S clock.
