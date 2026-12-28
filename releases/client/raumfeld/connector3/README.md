# Galdrun for Raumfeld Connector 3 / Teufel Streamer

This turns your Connector 3 (Teufel Streamer) into a Galdrun room. After the
update it starts Galdrun by itself every time it is switched on.

> **Before you start:** this replaces the Teufel/Raumfeld software on the
> device. The Teufel and Raumfeld apps will no longer work with it. Do not
> unplug the power while the update is running.

## What you need

- A USB stick, formatted as **FAT32** (most sticks up to 32 GB already are).
  Anything already on the stick can stay; only the file below is added.
- The file **`connect3.img`** from this folder.

## Install

1. **Copy the file.** Copy `connect3.img` onto the USB stick. Put it directly
   on the stick, not into a folder, and do not rename it.
2. **Switch the Connector 3 off.** Pull out its power plug.
3. **Plug in the USB stick.**
4. **Hold the Reset button and switch it on.** Keep holding Reset, plug the
   power back in, and keep holding for about 10 seconds, then let go. If
   nothing happens, unplug the power and try again; the first try sometimes
   misses.
5. **Wait.** The update checks the file, installs itself and then restarts the
   Connector 3 into Galdrun on its own. This takes a few minutes.
6. **Remove the USB stick** once Galdrun is running (the room appears in
   Galdrun). No manual power-cycle is needed.

The stick keeps a log of the update, `galdrun-install.log`. If the update
failed, the Connector 3 stays in the installer instead of restarting: start
again from step 2. The update starts clean: all settings (room, network,
sound, buttons, Bluetooth pairings) are reset, and the Connector 3 shows up
in Galdrun as a new room.

Later Galdrun **client** updates do not need the stick: the room's page in the
Galdrun server's web interface offers **Update** when a newer version exists,
and the server sends it to the device.

## Going back to the Teufel software

The update can be undone with Teufel's official reinstallation for the
Streamer: put Teufel's firmware file on the USB stick instead of Galdrun's
`connect3.img` and follow
[Teufel Raumfeld devices: reinstalling the firmware](https://support.teufel.de/hc/en-us/articles/360001499849-Teufel-Raumfeld-devices-reinstalling-the-firmware)
([Deutsch](https://support.teufel.de/hc/de/articles/360001499849-Teufel-Raumfeld-Ger%C3%A4te-Neuinstallation-der-Firmware)).
Your Galdrun settings are removed.

## Connect it to your network

- **With a network cable:** plug it in. The Connector 3 gets its address from
  your router, usually automatically (DHCP), and shows up in Galdrun.
- **With Wi-Fi:** without a network cable, the Connector 3 opens its own Wi-Fi
  network:
  1. On your phone or computer, join the Wi-Fi network **`Galdrun-Connector3-<id>`**
     (`<id>`: six letters/digits of the device), password **`galdrun-setup`**.
  2. Open **http://192.168.77.1:4720/** (or tap the phone's **Sign in to
     Wi-Fi** notification). If that does not work, temporarily disable mobile
     internet and try again.
  3. Choose your home Wi-Fi, enter its password and save.

  The Connector 3 then joins your home Wi-Fi and shows up in Galdrun.

You can open the same settings page later at `http://<device address>:4720/`
to change the room name, device name, network, sound, buttons and Bluetooth.

The device never goes on the Internet by itself: its clock comes from your
router, or from the Galdrun server if the router does not provide the time.

## Outputs

The **analog (RCA)** and the **optical (TOSLINK)** outputs play the same music
at the same time. The volume set in Galdrun changes the analog output; the
optical output always carries the full, unchanged signal for an amplifier or
DAC with its own volume control.

## Bluetooth

- **Phone to Connector 3:** press the Bluetooth button on the back once to
  start pairing, then pick the Connector 3 on your phone. While the phone
  plays, the room plays the phone's music.
- **Connector 3 to headphones or a speaker:** put the headphones into pairing
  mode and hold the Bluetooth button (it picks the nearest one), or search for
  them in the **Bluetooth** card on the settings page. They then appear in
  Galdrun as a room of their own, "<room name> (BT-Client)".

**Remote login (optional, for experts):** SSH is off. To use it, open the
settings page, go to **Remote login (SSH)**, choose a password and turn it on;
then log in as `root`.

## Check the download (optional)

To make sure `connect3.img` was copied correctly, compare its fingerprint with
`usb_sha256` in `installer-manifest.json`. On Windows, open PowerShell and run
(replace `E:` with your USB stick's drive letter):

```powershell
Get-FileHash E:\connect3.img
```

The long number shown must match exactly. If it doesn't, copy the file again.
