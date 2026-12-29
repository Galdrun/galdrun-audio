# Galdrun for Raumfeld Connector 1

This turns your Raumfeld Connector 1 into a Galdrun speaker. After the update it
starts Galdrun by itself every time it is switched on.

> **Before you start:** this replaces the Raumfeld software on the device. The
> Raumfeld app will no longer work with it. Do not unplug the power while the update
> is running.

## What you need

- An old **USB 2.0 stick of at most 4 GB**, formatted as **FAT32**. Larger or newer
  sticks may not work with this device. Other files on it do not matter.
- The file **`connect.img`** from this folder.

## Install

1. **Copy the file.** Copy `connect.img` directly onto the stick, not into a folder,
   and do not rename it.
2. **Switch the Connector 1 off.** Pull out its power plug and plug in the stick.
3. **Hold the Reset and the standby button and plug the power back in.** Keep holding
   Reset for about 10 seconds, then let go.
4. **Wait.** The left light comes on, then the right one, for about a minute. Then the
   two lights change once a second while the update is running. This takes a few
   minutes.
5. **Let it restart automatically.** Both lights turn on briefly, then the Connector 1
   restarts into Galdrun. Remove the stick after that.

| Lights during the update | Meaning |
|---|---|
| Both blink very quickly in turn | The device could not load the file: see [If the stick does not work](#if-the-stick-does-not-work) |
| One stays on, the other blinks quickly | The update failed: copy `connect.img` again and repeat the steps |

After a failed update, `galdrun-install.txt` on the stick says what went wrong.

### If the stick does not work

The Connector 1 is an old device and does not start from every USB stick. When both
lights keep blinking very quickly in turn, it could not load the file. Nothing has been
changed on the device yet: pull the power plug and check, in this order:

1. **Is the file right?** `connect.img` is directly on the stick, not in a folder, and
   not renamed (not `connect(1).img`). Copy it again and eject the stick before you pull
   it out.
2. **Is the stick FAT32?** Not exFAT or NTFS. Formatting deletes everything on it.
3. **Did you hold both buttons?** Reset and standby together while you plug in the power,
   and Reset for another 10 seconds.
4. **Try another stick**, as old and small as you can find: USB 2.0, at most 4 GB. In our
   tests the first stick was not accepted; a 2 GB Kingston DataTraveler 101 G2 worked.

## Going back to the Raumfeld software

Put Teufel's official
[`connect.img`](https://testing.raumfeld.com/beta/images/connect.img) onto the stick
instead of Galdrun's and repeat the same steps
([Teufel's instructions](https://z3n-ds1-fbusch.zendesk.com/hc/en-us/articles/10179846846234-devil-Streaming-Raumfeld-devices-Firmware-recovery-repair)).
Your Galdrun settings are removed.

## Connect it to your network

- **With a network cable:** plug it in. The Connector 1 shows up in Galdrun.
- **With Wi-Fi:** without a network cable, the Connector 1 opens its own Wi-Fi network:
  1. On your phone or computer, join **`Galdrun-Connector1-<id>`** (`<id>`: six
     letters/digits of the device), password **`galdrun-setup`**.
  2. Open the setup page when prompted, or open **http://192.168.77.1:4720/**.
  3. Choose your home Wi-Fi, enter its password and save.

You can open the same settings page later at `http://<device address>:4720/`.

**Remote login (optional, for experts):** SSH is off. To use it, open the settings
page, go to **Remote login (SSH)**, choose a password and turn it on; then log in as
`root`.

## Sound outputs

"Analog + Digital" (default), "Analog" and "Digital", 16 or 24 bit, up to 96 kHz.

## Bluetooth (optional)

With a USB Bluetooth adapter plugged in, phones can play to the Connector 1. The settings
page then has a Bluetooth section.

## What the lights mean

After the update, in normal use:

| Lights | Meaning |
|---|---|
| One blinks slowly, the other is off | Starting up |
| One on, the other blinks slowly (once a second) | Looking for the Galdrun server: check that the server is running and on the same network |
| One on, the other blinks twice every 2 seconds | Not set up yet |
| Both on | Ready to play |
| One on, the other blinks quickly | Something is wrong: unplug the power, wait 10 seconds, plug it back in. If it stays like this, install the update again |
| Both blink together | Galdrun has crashed: unplug the power and start again |
| Both off | Standby or switched off; it wakes up when you play music to it |

## Check the download (optional)

The fingerprint of `connect.img` is `image_sha256` in `installer-manifest.json`. On
Windows (replace `E:` with your stick's drive letter):

```powershell
Get-FileHash E:\connect.img
```
