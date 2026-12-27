#pragma once

// The client's update from a package the server uploads (POST /api/update on
// the control port). The client never fetches anything itself.
//
// The work is split: the client receives the package and hands over to the
// updater script shipped beside it (galdrun-update.sh / galdrun-update.ps1),
// which checks the SHA-256, unpacks, tries the new binary with --version,
// swaps the files (the old ones go to .update/previous) and starts the new
// client with the same arguments. On Linux the client exec()s the script and
// the script exec()s the client, so the PID never changes and systemd or
// start-stop-daemon keep tracking it. On Windows the script waits for this
// process to exit and starts the new one.
//
// The new client then runs on trial (.update/trial): it confirms once its
// server session is established. A trial run that ends before confirming --
// a crash, or no session within kTrialTimeoutNs -- is rolled back by the next
// start, through the same script.
//
// ESP32: there is no script and no file. The upload is the app image alone
// (releaseImage(), which the server takes out of the release archive), written
// straight into the free OTA slot as it arrives and checked against its
// SHA-256 at the end. The hand-over makes that slot the boot slot and
// restarts. The trial is the bootloader's rollback (pending verify): a restart
// before confirmTrial() boots the previous slot again.

#include <cstddef>
#include <cstdint>
#include <string>

namespace multiroom {
namespace self_update {

// How long a new version has to reach an established session.
constexpr uint64_t kTrialTimeoutNs = 180ULL * 1000000000ULL;

// The release archive this build matches ("linux-armv7", "windows-x64", the
// ESP32 board "esp32-a1s"), or empty where there is none (an unknown
// architecture).
const char* releaseTarget();

// The file of the release archive this client takes instead of the whole
// archive ("galdrun-client.bin" on the ESP32), or empty.
const char* releaseImage();

// The program that started this client updates its files, not this client.
void setManaged();

// Why this install cannot update itself, empty when it can.
std::string unsupportedReason();

// Where an uploaded package is stored: <install dir>/.update/package.tar.gz
// (Linux) or package.zip (Windows); empty on the ESP32, which has no file.
std::string packagePath();

// Receiving an upload of `size` bytes with the given SHA-256, piece by piece.
// beginPackage drops an unfinished upload and returns this one's number (0 on
// failure); the others refuse a number that is no longer the current one.
// finishPackage keeps the package once all of it is in; abortPackage drops it.
unsigned beginPackage(size_t size, const std::string& sha256, std::string& error);
bool writePackagePart(unsigned package, const char* data, size_t size, std::string& error);
bool finishPackage(unsigned package, std::string& error);
void abortPackage(unsigned package);

// A complete package is waiting for the update command.
bool packageReady();

enum class Trial
{
    None,    // no update is being tried
    Running, // this start is the new version's trial
    Failed   // the previous trial run ended without confirming: roll back
};

// Called once at start-up with this run's config path (--config, else the
// default location). Marks a pending trial as running. A trial the updater
// recorded for another config is None here: a second client in the same folder
// (the Connector 3 Bluetooth headphone client) leaves it alone. A trial file
// that names no config (an older updater wrote it) belongs to any client.
Trial beginTrial(const std::string& configPath);

// An update of this folder is on trial, whichever client owns it: the folder
// has one rollback copy, so no client installs another until it is resolved.
bool trialPending();

// The trial run is healthy; the update stays.
void confirmTrial();

// The trial run stopped normally before it could confirm: the next start
// runs the trial again instead of rolling back.
void deferTrial();

// Replaces this process with the updater (Linux; returns only on failure) or
// starts it to run after this process exits (Windows; returns true); on the
// ESP32 boots the new slot (install) or the previous one (rollback) and never
// returns, restarting the current one when that fails. action is
// "install" (with the package's sha256) or "rollback". configPath is the
// config beginTrial is given; the updater records it as the trial's owner.
// argv is this process's own command line, which the updater starts the client
// with again. "kernel" (Linux appliances) hands the uploaded package to the
// firmware's kernel updater instead (kernelStatus()).
bool handOver(const std::string& action, const std::string& sha256,
              const std::string& configPath, int argc, char** argv, std::string& error);

// OTA kernel updates of the Buildroot appliances: the firmware's
// galdrun-kernel-update takes a kernel bundle that the server uploads like a
// client package (POST /api/kernel-update, then handOver("kernel")), writes
// it and reboots into it; when that fails it starts the client again
// (hardware/buildroot/board/common/overlay/usr/sbin/galdrun-kernel-update).
// present is false everywhere else.
struct KernelStatus
{
    bool present = false;
    std::string target;  // the board, "raumfeld-connector2", "raspberrypi-rpi4"
    std::string version; // "6.12.112.1", from the running kernel's release
    bool supported = false;
    std::string reason;  // why not, when !supported
    bool trial = false;  // a new kernel waits for confirmKernel
    std::string error;   // why the last kernel update failed
};
KernelStatus kernelStatus();

// The server session is up: a kernel on trial stays (a Pi would otherwise
// boot the previous one again). Returns at once.
void confirmKernel();

} // namespace self_update
} // namespace multiroom
