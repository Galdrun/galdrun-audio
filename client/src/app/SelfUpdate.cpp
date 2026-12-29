#include "app/SelfUpdate.h"

#include "util/FileUtil.h"

#include <cstdio>
#include <mutex>

#if defined(ESP_PLATFORM)
#include "esp_log.h"
#include "esp_ota_ops.h"
#include "esp_system.h"
#include "esp_idf_version.h"
// ESP-IDF 6 has Mbed TLS 4, whose only hashing API is PSA.
#if ESP_IDF_VERSION_MAJOR >= 6
#include "psa/crypto.h"
#else
#include "mbedtls/sha256.h"
#endif
#include <cstring>
#elif defined(_WIN32)
#include <windows.h>
#elif defined(__linux__)
#include <cerrno>
#include <cstdlib>
#include <cstring>
#include <limits.h>
#include <sys/vfs.h>
#include <unistd.h>
#include <vector>
#endif

namespace multiroom {
namespace self_update {
namespace {

#if defined(__linux__) && !defined(ESP_PLATFORM)
const char* const kKernelTool = "/usr/sbin/galdrun-kernel-update";
#endif

#if defined(_WIN32)
const char* const kScript = "galdrun-update.ps1";
const char* const kPackage = "package.zip";
#else
const char* const kScript = "galdrun-update.sh";
const char* const kPackage = "package.tar.gz";
#endif

#if !defined(ESP_PLATFORM)
std::string installDirectory()
{
#if defined(_WIN32)
    wchar_t path[MAX_PATH];
    const DWORD length = ::GetModuleFileNameW(nullptr, path, MAX_PATH);
    if (length == 0 || length >= MAX_PATH)
        return {};
    return fileutil::directoryOf(fileutil::fromWide(path));
#else
    char path[PATH_MAX];
    const ssize_t length = ::readlink("/proc/self/exe", path, sizeof(path) - 1);
    if (length <= 0)
        return {};
    path[length] = '\0';
    return fileutil::directoryOf(path);
#endif
}

std::string workDirectory()
{
    return fileutil::joinPath(installDirectory(), ".update");
}

std::string trialPath()
{
    return fileutil::joinPath(workDirectory(), "trial");
}

std::string scriptPath()
{
    return fileutil::joinPath(installDirectory(), kScript);
}

// The --config the trial file named, kept for deferTrial.
std::string& trialOwner()
{
    static std::string owner;
    return owner;
}
#endif

#if defined(ESP_PLATFORM)
struct Sha256
{
#if ESP_IDF_VERSION_MAJOR >= 6
    psa_hash_operation_t state = PSA_HASH_OPERATION_INIT;
    void start() { psa_hash_setup(&state, PSA_ALG_SHA_256); }
    void update(const unsigned char* data, size_t size) { psa_hash_update(&state, data, size); }
    // A failure on the way leaves the digest zero, which matches no image.
    void finish(unsigned char (&digest)[32])
    {
        size_t size = 0;
        psa_hash_finish(&state, digest, sizeof(digest), &size);
        free();
    }
    void free() { psa_hash_abort(&state); }
#else
    mbedtls_sha256_context state;
    void start()
    {
        mbedtls_sha256_init(&state);
        mbedtls_sha256_starts(&state, 0);
    }
    void update(const unsigned char* data, size_t size) { mbedtls_sha256_update(&state, data, size); }
    void finish(unsigned char (&digest)[32])
    {
        mbedtls_sha256_finish(&state, digest);
        free();
    }
    void free() { mbedtls_sha256_free(&state); }
#endif
};
#endif

// The upload being received, written by the control server's thread; the
// update command and the hand-over read what it left from the main loop.
struct Upload
{
    unsigned number = 0; // 0: none
#if defined(ESP_PLATFORM)
    esp_ota_handle_t handle = 0;
    const esp_partition_t* slot = nullptr;
    Sha256 sha;
    std::string expected;
#else
    std::FILE* file = nullptr;
#endif
};

std::mutex g_packageMutex;
Upload g_upload;
unsigned g_lastPackage = 0;
#if defined(ESP_PLATFORM)
const char* const kTag = MULTIROOM_BRAND_SLUG;
// The slot holding a complete, checked image, and that image's SHA-256.
const esp_partition_t* g_readySlot = nullptr;
std::string g_readySha256;

bool runningOnTrial()
{
    esp_ota_img_states_t state;
    const esp_partition_t* running = esp_ota_get_running_partition();
    return running != nullptr && esp_ota_get_state_partition(running, &state) == ESP_OK &&
           state == ESP_OTA_IMG_PENDING_VERIFY;
}

std::string hex(const unsigned char* data, size_t size)
{
    static const char kDigits[] = "0123456789abcdef";
    std::string out;
    for (size_t i = 0; i < size; ++i)
    {
        out += kDigits[data[i] >> 4];
        out += kDigits[data[i] & 15];
    }
    return out;
}
#endif

// With g_packageMutex held.
void dropUpload()
{
    if (g_upload.number == 0)
        return;
#if defined(ESP_PLATFORM)
    esp_ota_abort(g_upload.handle);
    g_upload.sha.free();
#else
    std::fclose(g_upload.file);
    fileutil::removeFile(packagePath() + ".part");
#endif
    g_upload = Upload();
}

#if defined(_WIN32)
std::string base64(const std::string& text)
{
    static const char kAlphabet[] =
        "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
    std::string out;
    for (size_t i = 0; i < text.size(); i += 3)
    {
        const size_t left = text.size() - i;
        const unsigned value = (static_cast<unsigned char>(text[i]) << 16) |
                               (left > 1 ? static_cast<unsigned char>(text[i + 1]) << 8 : 0) |
                               (left > 2 ? static_cast<unsigned char>(text[i + 2]) : 0);
        out += kAlphabet[(value >> 18) & 63];
        out += kAlphabet[(value >> 12) & 63];
        out += left > 1 ? kAlphabet[(value >> 6) & 63] : '=';
        out += left > 2 ? kAlphabet[value & 63] : '=';
    }
    return out;
}

// This process's command line after the program name, quoted as it came, so
// the updater can start the next client with exactly the same arguments.
std::string argumentTail()
{
    const wchar_t* line = ::GetCommandLineW();
    // The program name ends at the closing quote when quoted, else at a blank
    // (the rule CommandLineToArgvW applies to it).
    if (*line == L'"')
    {
        ++line;
        while (*line != L'\0' && *line != L'"')
            ++line;
        if (*line == L'"')
            ++line;
    }
    else
    {
        while (*line != L'\0' && *line != L' ' && *line != L'\t')
            ++line;
    }
    while (*line == L' ' || *line == L'\t')
        ++line;
    return fileutil::fromWide(line);
}
#endif

} // namespace

const char* releaseTarget()
{
#if defined(ESP_PLATFORM)
    return MULTIROOM_BOARD; // an image only plays through its own board's wiring
#elif defined(_WIN32) && (defined(_M_X64) || defined(__x86_64__))
    return "windows-x64";
#elif defined(__linux__) && defined(__x86_64__)
    return "linux-x64";
#elif defined(__linux__) && defined(__i386__)
    return "linux-x86";
#elif defined(__linux__) && defined(__aarch64__) && defined(__ARM_ARCH) && __ARM_ARCH >= 9
    return "linux-armv9";
#elif defined(__linux__) && defined(__aarch64__)
    return "linux-armv8";
#elif defined(__linux__) && defined(__ARM_ARCH) && __ARM_ARCH == 7
    return "linux-armv7";
#elif defined(__linux__) && defined(__ARM_ARCH) && __ARM_ARCH == 6
    return "linux-armv6";
#elif defined(__linux__) && defined(__ARM_ARCH) && __ARM_ARCH == 5
    return "linux-armv5";
#else
    return "";
#endif
}

const char* releaseImage()
{
#if defined(ESP_PLATFORM)
    return MULTIROOM_BRAND_SLUG "-client.bin";
#else
    return "";
#endif
}

namespace {
bool g_managed = false; // set before any thread that reads it starts
}

void setManaged()
{
    g_managed = true;
}

std::string unsupportedReason()
{
    if (g_managed)
        return "the Galdrun server runs this client and updates it together with itself";
#if defined(ESP_PLATFORM)
    if (esp_ota_get_next_update_partition(nullptr) == nullptr)
        return "this board's flash has no second app slot; flash it once by USB";
    return {};
#else
    if (*releaseTarget() == '\0')
        return "there is no release for this architecture";
    const std::string directory = installDirectory();
    if (directory.empty())
        return "the client's own folder is unknown";
    if (!fileutil::exists(scriptPath()))
        return std::string("this install has no updater (") + kScript + "); update it once by hand";
#if defined(_WIN32)
    if (!fileutil::createDirectories(workDirectory()))
        return "the client's folder is not writable";
    const std::string probe = fileutil::joinPath(workDirectory(), "write-test");
    std::FILE* file = fileutil::openFile(probe, "wb");
    if (file == nullptr)
        return "the client's folder is not writable";
    std::fclose(file);
    fileutil::removeFile(probe);
#else
    if (::access(directory.c_str(), W_OK) != 0)
        return "the client's folder is not writable";
    struct statfs info;
    // A RAM file system forgets the update at the next boot: such an image is
    // updated as a whole (Connector 3).
    if (::statfs(directory.c_str(), &info) == 0 &&
        (info.f_type == 0x01021994 /* tmpfs */ || info.f_type == static_cast<decltype(info.f_type)>(0x858458f6) /* ramfs */))
        return "the client runs from RAM; update the firmware image instead";
#endif
    return {};
#endif
}

std::string packagePath()
{
#if defined(ESP_PLATFORM)
    return {};
#else
    return fileutil::joinPath(workDirectory(), kPackage);
#endif
}

unsigned beginPackage(size_t size, const std::string& sha256, std::string& error)
{
    std::lock_guard<std::mutex> lock(g_packageMutex);
    dropUpload();
#if defined(ESP_PLATFORM)
    const esp_partition_t* slot = esp_ota_get_next_update_partition(nullptr);
    if (slot == nullptr)
    {
        error = "no app slot to write";
        return 0;
    }
    if (size > slot->size)
    {
        error = "the image (" + std::to_string(size) + " bytes) is larger than the app slot (" +
                std::to_string(slot->size) + " bytes)";
        return 0;
    }
    // Written over from here on, so no longer what the update command boots.
    if (g_readySlot == slot)
        g_readySlot = nullptr;
    // Erased as it is written, not all at once up front: one sector at a time
    // keeps the flash cache, and with it Wi-Fi and the audio, running.
    const esp_err_t result = esp_ota_begin(slot, OTA_WITH_SEQUENTIAL_WRITES, &g_upload.handle);
    if (result != ESP_OK)
    {
        error = std::string("cannot write the app slot: ") + esp_err_to_name(result);
        g_upload = Upload();
        return 0;
    }
    g_upload.slot = slot;
    g_upload.expected = sha256;
    g_upload.sha.start();
#else
    (void)size;
    (void)sha256; // the updater script checks it
    if (!fileutil::createDirectories(workDirectory()))
    {
        error = "cannot create " + workDirectory();
        return 0;
    }
    const std::string part = packagePath() + ".part";
    g_upload.file = fileutil::openFile(part, "wb");
    if (g_upload.file == nullptr)
    {
        error = "cannot write " + part;
        return 0;
    }
#endif
    if (++g_lastPackage == 0)
        ++g_lastPackage;
    g_upload.number = g_lastPackage;
    return g_upload.number;
}

bool writePackagePart(unsigned package, const char* data, size_t size, std::string& error)
{
    std::lock_guard<std::mutex> lock(g_packageMutex);
    if (package == 0 || package != g_upload.number)
    {
        error = "another upload replaced this one";
        return false;
    }
#if defined(ESP_PLATFORM)
    const esp_err_t result = esp_ota_write(g_upload.handle, data, size);
    if (result != ESP_OK)
    {
        error = std::string("cannot write the app slot: ") + esp_err_to_name(result);
        dropUpload();
        return false;
    }
    g_upload.sha.update(reinterpret_cast<const unsigned char*>(data), size);
#else
    if (std::fwrite(data, 1, size, g_upload.file) != size)
    {
        error = "cannot write " + packagePath() + ".part";
        dropUpload();
        return false;
    }
#endif
    return true;
}

bool finishPackage(unsigned package, std::string& error)
{
    std::lock_guard<std::mutex> lock(g_packageMutex);
    if (package == 0 || package != g_upload.number)
    {
        error = "another upload replaced this one";
        return false;
    }
#if defined(ESP_PLATFORM)
    unsigned char digest[32] = {};
    g_upload.sha.finish(digest);
    const std::string actual = hex(digest, sizeof(digest));
    const esp_partition_t* slot = g_upload.slot;
    const std::string expected = g_upload.expected;
    // esp_ota_end releases the handle whatever it answers.
    const esp_err_t result = esp_ota_end(g_upload.handle);
    g_upload = Upload();
    if (actual != expected)
    {
        error = "the image's SHA-256 is " + actual + ", not " + expected;
        return false;
    }
    // Checks the image's header, segments and chip.
    if (result != ESP_OK)
    {
        error = std::string("not an image for this chip: ") + esp_err_to_name(result);
        return false;
    }
    esp_app_desc_t description;
    if (esp_ota_get_partition_description(slot, &description) != ESP_OK ||
        std::strcmp(description.project_name, MULTIROOM_BRAND_SLUG "-client") != 0)
    {
        error = "not a " MULTIROOM_BRAND_SLUG "-client image";
        return false;
    }
    g_readySlot = slot;
    g_readySha256 = actual;
    ESP_LOGI(kTag, "update image %s written to %s", description.version, slot->label);
    return true;
#else
    const std::string target = packagePath();
    const std::string part = target + ".part";
    const bool closed = std::fclose(g_upload.file) == 0;
    g_upload = Upload();
    if (!closed || !fileutil::renameFile(part, target))
    {
        fileutil::removeFile(part);
        error = "cannot write " + target;
        return false;
    }
    return true;
#endif
}

void abortPackage(unsigned package)
{
    std::lock_guard<std::mutex> lock(g_packageMutex);
    if (package != 0 && package == g_upload.number)
        dropUpload();
}

bool packageReady()
{
#if defined(ESP_PLATFORM)
    std::lock_guard<std::mutex> lock(g_packageMutex);
    return g_readySlot != nullptr;
#else
    return fileutil::exists(packagePath());
#endif
}

Trial beginTrial(const std::string& configPath)
{
#if defined(ESP_PLATFORM)
    // A trial that restarted before confirming never gets here: the bootloader
    // has booted the previous slot instead.
    (void)configPath;
    return runningOnTrial() ? Trial::Running : Trial::None;
#else
    // "pending <config>" or "running <config>"; no config names any client.
    std::string text;
    std::string error;
    if (!fileutil::readTextFile(trialPath(), text, error))
        return Trial::None;
    const size_t lineEnd = text.find_first_of("\r\n");
    const std::string line = text.substr(0, lineEnd);
    const size_t space = line.find(' ');
    const std::string state = line.substr(0, space);
    const std::string owner = space == std::string::npos ? std::string() : line.substr(space + 1);
    if (!owner.empty() && owner != configPath)
        return Trial::None; // another client in this folder is on trial
    trialOwner() = owner;
    if (state == "pending" &&
        fileutil::writeTextFileAtomic(trialPath(), "running " + owner + "\n", error))
        return Trial::Running;
    return Trial::Failed;
#endif
}

bool trialPending()
{
#if defined(ESP_PLATFORM)
    return runningOnTrial();
#else
    return fileutil::exists(trialPath());
#endif
}

void confirmTrial()
{
#if defined(ESP_PLATFORM)
    esp_ota_mark_app_valid_cancel_rollback();
#else
    fileutil::removeFile(trialPath());
#endif
}

void deferTrial()
{
    // The ESP32 has no normal stop: any restart during the trial rolls back.
#if !defined(ESP_PLATFORM)
    std::string error;
    fileutil::writeTextFileAtomic(trialPath(), "pending " + trialOwner() + "\n", error);
#endif
}

bool handOver(const std::string& action, const std::string& sha256,
              const std::string& configPath, int argc, char** argv, std::string& error)
{
#if defined(ESP_PLATFORM)
    (void)configPath;
    (void)argc;
    (void)argv;
    if (action == "rollback")
    {
        // Returns only when there is no previous slot to go back to.
        const esp_err_t result = esp_ota_mark_app_invalid_rollback_and_reboot();
        error = std::string("cannot roll back: ") + esp_err_to_name(result);
    }
    else
    {
        std::lock_guard<std::mutex> lock(g_packageMutex);
        if (g_readySlot == nullptr)
            error = "no package: upload it with POST /api/update";
        else if (sha256 != g_readySha256)
            error = "the uploaded image's SHA-256 is " + g_readySha256 + ", not " + sha256;
        else
        {
            const esp_err_t result = esp_ota_set_boot_partition(g_readySlot);
            if (result == ESP_OK)
            {
                ESP_LOGI(kTag, "restarting into %s", g_readySlot->label);
                esp_restart();
            }
            error = std::string("cannot boot the new slot: ") + esp_err_to_name(result);
        }
    }
    // Nothing else would start the client again.
    ESP_LOGE(kTag, "%s; restarting", error.c_str());
    esp_restart();
#elif defined(_WIN32)
    (void)argc;
    (void)argv;
    wchar_t systemRoot[MAX_PATH];
    const UINT rootLength = ::GetSystemDirectoryW(systemRoot, MAX_PATH);
    if (rootLength == 0 || rootLength >= MAX_PATH)
    {
        error = "cannot find the system folder";
        return false;
    }
    const std::string powershell =
        fileutil::fromWide(systemRoot) + "\\WindowsPowerShell\\v1.0\\powershell.exe";
    std::string command = "\"" + powershell + "\" -NoProfile -NonInteractive -ExecutionPolicy Bypass"
                          " -WindowStyle Hidden -File \"" + scriptPath() + "\" -Action " + action +
                          " -ClientPid " + std::to_string(::GetCurrentProcessId());
    if (!sha256.empty())
        command += " -Sha256 " + sha256;
    // Base64: the updater writes these bytes back unchanged as the owner.
    if (!configPath.empty())
        command += " -Owner " + base64(configPath);
    const std::string tail = argumentTail();
    if (!tail.empty())
        command += " -Arguments " + base64(tail);

    std::wstring wide = fileutil::toWide(command);
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process{};
    if (!::CreateProcessW(nullptr, &wide[0], nullptr, nullptr, FALSE,
                          CREATE_NO_WINDOW | CREATE_NEW_PROCESS_GROUP, nullptr, nullptr,
                          &startup, &process))
    {
        error = "cannot start the updater (error " + std::to_string(::GetLastError()) + ")";
        return false;
    }
    ::CloseHandle(process.hThread);
    ::CloseHandle(process.hProcess);
    return true;
#else
    std::vector<char*> args;
    args.push_back(const_cast<char*>("sh"));
#if defined(__linux__)
    if (action == "kernel")
    {
        // galdrun-kernel-update install PACKAGE SHA256 CLIENT [ARGUMENTS...]:
        // the client to start again when the kernel cannot be written.
        const std::string package = packagePath();
        char self[PATH_MAX];
        const ssize_t length = ::readlink("/proc/self/exe", self, sizeof(self) - 1);
        if (length <= 0)
        {
            error = "the client's own path is unknown";
            return false;
        }
        self[length] = '\0';
        args.push_back(const_cast<char*>(kKernelTool));
        args.push_back(const_cast<char*>("install"));
        args.push_back(const_cast<char*>(package.c_str()));
        args.push_back(const_cast<char*>(sha256.c_str()));
        args.push_back(self);
        for (int i = 1; i < argc; ++i)
            args.push_back(argv[i]);
        args.push_back(nullptr);
        ::execv("/bin/sh", args.data());
        error = std::string("cannot run the kernel updater: ") + std::strerror(errno);
        return false;
    }
#endif
    const std::string script = scriptPath();
    args.push_back(const_cast<char*>(script.c_str()));
    args.push_back(const_cast<char*>(action.c_str()));
    if (!sha256.empty())
        args.push_back(const_cast<char*>(sha256.c_str()));
    for (int i = 1; i < argc; ++i)
        args.push_back(argv[i]);
    args.push_back(nullptr);
    // The trial's owner, apart from the client arguments: the script does not
    // have to parse those (--config <path> and --config=<path>).
    ::setenv("GALDRUN_TRIAL_OWNER", configPath.c_str(), 1);
    ::execv("/bin/sh", args.data());
    ::unsetenv("GALDRUN_TRIAL_OWNER");
    error = std::string("cannot run the updater: ") + std::strerror(errno);
    return false;
#endif
}

KernelStatus kernelStatus()
{
    KernelStatus status;
#if defined(__linux__) && !defined(ESP_PLATFORM)
    if (::access(kKernelTool, X_OK) != 0)
        return status;
    std::FILE* pipe = ::popen((std::string(kKernelTool) + " status 2>/dev/null").c_str(), "r");
    if (pipe == nullptr)
        return status;
    char line[512];
    while (std::fgets(line, sizeof(line), pipe) != nullptr)
    {
        std::string text(line);
        while (!text.empty() && (text.back() == '\n' || text.back() == '\r'))
            text.pop_back();
        const size_t equals = text.find('=');
        if (equals == std::string::npos)
            continue;
        const std::string key = text.substr(0, equals);
        const std::string value = text.substr(equals + 1);
        if (key == "target")
            status.target = value;
        else if (key == "version")
            status.version = value;
        else if (key == "supported")
            status.supported = value == "1";
        else if (key == "reason")
            status.reason = value;
        else if (key == "trial")
            status.trial = value == "1";
        else if (key == "error")
            status.error = value;
    }
    status.present = ::pclose(pipe) == 0;
    if (!status.present)
        status = KernelStatus();
#endif
    return status;
}

void confirmKernel()
{
#if defined(__linux__) && !defined(ESP_PLATFORM)
    if (::access(kKernelTool, X_OK) != 0)
        return;
    // In the background: a Pi rewrites its config.txt.
    if (std::system((std::string(kKernelTool) + " confirm >/dev/null 2>&1 &").c_str()) != 0)
        std::fprintf(stderr, "cannot start %s confirm\n", kKernelTool);
#endif
}

} // namespace self_update
} // namespace multiroom
