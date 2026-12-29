# Galdrun for Raumfeld Connector 1 (test image)

This starts Galdrun on your Raumfeld Connector 1 **from a USB stick**. It installs
nothing: the Raumfeld software stays on the device. Pull the power and the stick, and
the Connector 1 starts as before.

> **Good to know:** settings are gone after every restart, and the device appears as a
> new room each time.

## What you need

- An old **USB 2.0 stick of at most 4 GB**, formatted as **FAT32**. Larger or newer
  sticks may not start. Other files on it do not matter.
- The file **`connect.img`** from this folder.

## Start

1. **Copy the file.** Copy `connect.img` directly onto the stick, not into a folder,
   and do not rename it.
2. **Switch the Connector 1 off.** Pull out its power plug and plug in the stick.
3. **Hold the Reset and the standby button and plug the power back in.** Keep holding
   Reset for about 10 seconds, then let go.
4. **Wait.** The left light comes on, then the right one. After about a minute the
   Connector 1 shows up in Galdrun.

Leave the stick plugged in while you use it. **If both lights blink quickly in turn**,
the device did not find or could not load the image: try another stick.

## Connect it to your network

- **With a network cable:** plug it in. This is the tested way.
- **With Wi-Fi:** without a cable, the Connector 1 opens the Wi-Fi network
  **`Galdrun-Connector1-<id>`**, password **`galdrun-setup`**. Join it and open
  **http://192.168.77.1:4720/** to choose your home Wi-Fi. This is not fully tested yet.

## Sound outputs

"Analog + Digital" (default), "Analog" and "Digital", 16 or 24 bit, up to 96 kHz.

## If something goes wrong

The stick then holds `galdrun-log.txt`, written 1, 3 and 6 minutes after the start and
every 5 minutes after that; `galdrun-log-previous.txt` is from the start before. If both
lights blink together, Galdrun has crashed: unplug the power and start again.

## Check the download (optional)

The fingerprint of `connect.img` is `image_sha256` in `live-manifest.json`. On Windows
(replace `E:` with your stick's drive letter):

```powershell
Get-FileHash E:\connect.img
```
