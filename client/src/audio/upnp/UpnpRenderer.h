#pragma once

// A UPnP media renderer as a control point sees it: found by SSDP, described
// by XML over HTTP, commanded by SOAP. Blocking with timeouts; for a thread of
// its own. Everything a device sends is untrusted: answers are size-limited,
// and only the host that described itself is ever contacted.

#include <atomic>
#include <cstdint>
#include <string>
#include <utility>
#include <vector>

namespace multiroom {
namespace upnp {

struct Url
{
    std::string host; // a dotted IPv4 address, never a name
    uint16_t port = 80;
    std::string path = "/";
};

bool parseUrl(const std::string& text, Url& out);

// "uuid:..." or an http:// address of a device description.
bool isValidRendererSetting(const std::string& text);

std::string xmlEscape(const std::string& text);
// The text of the first element with this local name at or after `from`,
// unescaped; false when there is none.
bool xmlText(const std::string& xml, const std::string& name, std::string& out, size_t from = 0);

class Renderer
{
public:
    using Arguments = std::vector<std::pair<std::string, std::string>>;

    // `cancel` ends a wait early.
    explicit Renderer(const std::atomic<bool>& cancel) : cancel_(cancel) {}

    // Finds the renderer `setting` names and reads its description. Its
    // address may change with every restart, so it is looked up, not stored.
    bool find(const std::string& setting, std::string& error);
    bool isFound() const { return !controlPath_.empty(); }
    void forget() { controlPath_.clear(); }

    // One AVTransport action on instance 0. `unreachable` tells a device that
    // did not answer from one that refused.
    bool action(const std::string& name, const Arguments& arguments, int timeoutMs,
                std::string& answer, std::string& error, bool* unreachable = nullptr) const;

    const std::string& name() const { return name_; }
    const std::string& host() const { return base_.host; }
    // This machine's address on the network the renderer is on.
    const std::string& localAddress() const { return localAddress_; }

private:
    bool describe(const std::string& location, std::string& error);

    const std::atomic<bool>& cancel_;
    Url base_;
    std::string controlPath_;
    std::string serviceType_;
    std::string name_;
    std::string udn_;
    std::string localAddress_;
};

} // namespace upnp
} // namespace multiroom
