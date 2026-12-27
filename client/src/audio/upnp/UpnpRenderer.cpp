#include "audio/upnp/UpnpRenderer.h"

#include "net/Socket.h"
#include "util/Logger.h"
#include "util/Time.h"

#if defined(_WIN32)
#  include <iphlpapi.h>
#else
#  include <ifaddrs.h>
#  include <net/if.h>
#endif

#include <algorithm>
#include <cstdlib>
#include <cstring>

namespace multiroom {
namespace upnp {
namespace {

constexpr size_t kMaxAnswerBytes = 256 * 1024;
constexpr int kDescriptionTimeoutMs = 3000;
constexpr int kSearchMs = 3000;
constexpr size_t kMaxFound = 32;
constexpr uint64_t kNsPerMs = 1000000ULL;

char lower(char c)
{
    return c >= 'A' && c <= 'Z' ? static_cast<char>(c - 'A' + 'a') : c;
}

std::string lowered(std::string text)
{
    std::transform(text.begin(), text.end(), text.begin(), lower);
    return text;
}

bool startsWith(const std::string& text, const char* prefix)
{
    return text.compare(0, std::strlen(prefix), prefix) == 0;
}

// Closes on every way out of a function.
struct Closing
{
    explicit Closing(net::Socket s) : socket(s) {}
    ~Closing() { net::closeSocket(socket); }
    Closing(const Closing&) = delete;
    Closing& operator=(const Closing&) = delete;
    net::Socket socket;
};

enum class Ready
{
    Yes,
    TimedOut,
    Cancelled
};

Ready waitFor(net::Socket socket, bool write, uint64_t deadlineNs, const std::atomic<bool>& cancel)
{
    for (;;)
    {
        if (cancel.load())
            return Ready::Cancelled;
        const uint64_t now = monotonicNowNs();
        if (now >= deadlineNs)
            return Ready::TimedOut;
        const uint64_t waitMs = std::min<uint64_t>((deadlineNs - now) / kNsPerMs + 1, 50);
        fd_set set;
        fd_set failed;
        FD_ZERO(&set);
        FD_ZERO(&failed);
        FD_SET(socket, &set);
        FD_SET(socket, &failed); // Windows reports a refused connect only here
        timeval timeout;
        timeout.tv_sec = 0;
        timeout.tv_usec = static_cast<int>(waitMs) * 1000;
        int highest = 0;
#if !defined(_WIN32)
        highest = socket;
#endif
        if (::select(highest + 1, write ? nullptr : &set, write ? &set : nullptr, &failed,
                     &timeout) > 0)
            return Ready::Yes;
    }
}

// The header's value, or empty. `head` is the status line and the headers.
std::string headerValue(const std::string& head, const std::string& name)
{
    const std::string wanted = lowered(name) + ":";
    size_t at = 0;
    while (at < head.size())
    {
        size_t end = head.find('\n', at);
        if (end == std::string::npos)
            end = head.size();
        const std::string line = head.substr(at, end - at);
        if (lowered(line.substr(0, wanted.size())) == wanted)
        {
            const size_t first = line.find_first_not_of(" \t", wanted.size());
            const size_t last = line.find_last_not_of(" \t\r");
            return first == std::string::npos || last < first
                       ? std::string()
                       : line.substr(first, last - first + 1);
        }
        at = end + 1;
    }
    return std::string();
}

bool unchunk(const std::string& in, std::string& out)
{
    out.clear();
    size_t at = 0;
    for (;;)
    {
        const size_t end = in.find("\r\n", at);
        if (end == std::string::npos)
            return false;
        const std::string line = in.substr(at, end - at);
        char* parsed = nullptr;
        const unsigned long size = std::strtoul(line.c_str(), &parsed, 16);
        if (parsed == line.c_str() || size > kMaxAnswerBytes)
            return false;
        at = end + 2;
        if (size == 0)
            return true;
        if (in.size() - at < size + 2)
            return false;
        out.append(in, at, size);
        at += size + 2;
    }
}

bool request(const Url& url, const std::string& text, int timeoutMs,
             const std::atomic<bool>& cancel, int& status, std::string& body,
             std::string* localAddress, std::string& error)
{
    const std::string where = url.host + ":" + std::to_string(url.port);
    const uint64_t deadline = monotonicNowNs() + static_cast<uint64_t>(timeoutMs) * kNsPerMs;

    sockaddr_in address;
    std::memset(&address, 0, sizeof(address));
    address.sin_family = AF_INET;
    address.sin_port = htons(url.port);
    if (::inet_pton(AF_INET, url.host.c_str(), &address.sin_addr) != 1)
    {
        error = where + " is not an IPv4 address";
        return false;
    }

    const Closing connection(::socket(AF_INET, SOCK_STREAM, IPPROTO_TCP));
    if (connection.socket == net::kInvalidSocket || !net::setNonBlocking(connection.socket))
    {
        error = "no socket: " + net::errorMessage(net::lastError());
        return false;
    }
    // Its result says only "in progress"; the outcome is SO_ERROR's.
    if (::connect(connection.socket, reinterpret_cast<const sockaddr*>(&address),
                  sizeof(address)) != 0 &&
        waitFor(connection.socket, true, deadline, cancel) != Ready::Yes)
    {
        error = where + " does not answer";
        return false;
    }
    int failure = 0;
    socklen_t length = static_cast<socklen_t>(sizeof(failure));
    ::getsockopt(connection.socket, SOL_SOCKET, SO_ERROR, reinterpret_cast<char*>(&failure),
                 &length);
    if (failure != 0)
    {
        error = where + ": " + net::errorMessage(failure);
        return false;
    }

    if (localAddress != nullptr)
    {
        sockaddr_in local;
        std::memset(&local, 0, sizeof(local));
        socklen_t size = static_cast<socklen_t>(sizeof(local));
        char buffer[INET_ADDRSTRLEN] = {};
        if (::getsockname(connection.socket, reinterpret_cast<sockaddr*>(&local), &size) != 0 ||
            ::inet_ntop(AF_INET, &local.sin_addr, buffer, sizeof(buffer)) == nullptr)
        {
            error = "no local address towards " + where;
            return false;
        }
        *localAddress = buffer;
    }

    size_t sent = 0;
    while (sent < text.size())
    {
        const int count = net::transmit(connection.socket, text.data() + sent,
                                        static_cast<int>(text.size() - sent));
        if (count > 0)
        {
            sent += static_cast<size_t>(count);
            continue;
        }
        if (count < 0 && net::wouldBlock(net::lastError()) &&
            waitFor(connection.socket, true, deadline, cancel) == Ready::Yes)
            continue;
        error = where + " closed the connection";
        return false;
    }

    std::string answer;
    size_t headEnd = std::string::npos;
    size_t expected = std::string::npos; // the whole answer, where it says so
    bool closed = false;
    while (!closed && (expected == std::string::npos || answer.size() < expected))
    {
        char buffer[4096];
        const int count = net::receive(connection.socket, buffer, static_cast<int>(sizeof(buffer)));
        if (count < 0)
        {
            if (net::wouldBlock(net::lastError()))
            {
                if (waitFor(connection.socket, false, deadline, cancel) == Ready::Yes)
                    continue;
                error = where + " did not finish its answer";
                return false;
            }
            closed = true; // a reset after a complete answer is still an answer
        }
        else if (count == 0)
            closed = true;
        else
            answer.append(buffer, static_cast<size_t>(count));

        if (answer.size() > kMaxAnswerBytes)
        {
            error = where + " sent too long an answer";
            return false;
        }
        if (headEnd == std::string::npos)
        {
            headEnd = answer.find("\r\n\r\n");
            if (headEnd != std::string::npos)
            {
                const std::string size = headerValue(answer.substr(0, headEnd), "Content-Length");
                if (!size.empty())
                {
                    const unsigned long value = std::strtoul(size.c_str(), nullptr, 10);
                    if (value > kMaxAnswerBytes)
                    {
                        error = where + " sent too long an answer";
                        return false;
                    }
                    expected = headEnd + 4 + value;
                }
            }
        }
    }

    if (headEnd == std::string::npos || !startsWith(answer, "HTTP/1.") || answer.size() < 12)
    {
        error = where + " sent no HTTP answer";
        return false;
    }
    if (expected != std::string::npos && answer.size() < expected)
    {
        error = where + " did not finish its answer";
        return false;
    }
    status = std::atoi(answer.c_str() + 9);
    const std::string head = answer.substr(0, headEnd);
    body = answer.substr(headEnd + 4);
    if (lowered(headerValue(head, "Transfer-Encoding")) == "chunked")
    {
        std::string whole;
        if (!unchunk(body, whole))
        {
            error = where + " sent a broken answer";
            return false;
        }
        body.swap(whole);
    }
    return true;
}

std::vector<in_addr> localAddresses()
{
    std::vector<in_addr> found;
#if defined(_WIN32)
    ULONG size = 32 * 1024;
    std::vector<unsigned char> storage;
    ULONG result = ERROR_BUFFER_OVERFLOW;
    for (int attempt = 0; attempt < 3 && result == ERROR_BUFFER_OVERFLOW; ++attempt)
    {
        storage.resize(size);
        result = ::GetAdaptersAddresses(AF_INET, GAA_FLAG_SKIP_ANYCAST | GAA_FLAG_SKIP_MULTICAST |
                                                     GAA_FLAG_SKIP_DNS_SERVER,
                                        nullptr,
                                        reinterpret_cast<IP_ADAPTER_ADDRESSES*>(storage.data()),
                                        &size);
    }
    if (result != NO_ERROR)
        return found;
    for (const IP_ADAPTER_ADDRESSES* a =
             reinterpret_cast<const IP_ADAPTER_ADDRESSES*>(storage.data());
         a != nullptr; a = a->Next)
    {
        if (a->OperStatus != IfOperStatusUp || a->IfType == IF_TYPE_SOFTWARE_LOOPBACK)
            continue;
        for (const IP_ADAPTER_UNICAST_ADDRESS* u = a->FirstUnicastAddress; u != nullptr;
             u = u->Next)
            found.push_back(reinterpret_cast<const sockaddr_in*>(u->Address.lpSockaddr)->sin_addr);
    }
#else
    ifaddrs* list = nullptr;
    if (::getifaddrs(&list) != 0)
        return found;
    for (const ifaddrs* i = list; i != nullptr; i = i->ifa_next)
    {
        if (i->ifa_addr == nullptr || i->ifa_addr->sa_family != AF_INET ||
            (i->ifa_flags & IFF_UP) == 0 || (i->ifa_flags & IFF_LOOPBACK) != 0)
            continue;
        sockaddr_in address;
        std::memcpy(&address, i->ifa_addr, sizeof(address));
        found.push_back(address.sin_addr);
    }
    ::freeifaddrs(list);
#endif
    return found;
}

struct Found
{
    std::string usn;
    std::string location;
};

// Asks on every interface: the default one may be a virtual switch on which
// nothing answers. Ends early once `udn` answered.
std::vector<Found> search(const std::string& udn, const std::atomic<bool>& cancel)
{
    std::vector<Found> found;
    std::vector<net::Socket> sockets;
    const std::string query = "M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\n"
                              "MAN: \"ssdp:discover\"\r\nMX: 2\r\n"
                              "ST: urn:schemas-upnp-org:device:MediaRenderer:1\r\n\r\n";
    sockaddr_in group;
    std::memset(&group, 0, sizeof(group));
    group.sin_family = AF_INET;
    group.sin_port = htons(1900);
    ::inet_pton(AF_INET, "239.255.255.250", &group.sin_addr);

    for (const in_addr& address : localAddresses())
    {
        const net::Socket socket = ::socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP);
        if (socket == net::kInvalidSocket)
            continue;
        sockaddr_in local;
        std::memset(&local, 0, sizeof(local));
        local.sin_family = AF_INET;
        local.sin_addr = address;
        if (!net::setNonBlocking(socket) ||
            ::bind(socket, reinterpret_cast<const sockaddr*>(&local), sizeof(local)) != 0)
        {
            net::closeSocket(socket);
            continue;
        }
        ::setsockopt(socket, IPPROTO_IP, IP_MULTICAST_IF, reinterpret_cast<const char*>(&address),
                     sizeof(address));
        for (int i = 0; i < 2; ++i) // a datagram can be lost
            ::sendto(socket, query.data(), static_cast<int>(query.size()), 0,
                     reinterpret_cast<const sockaddr*>(&group), sizeof(group));
        sockets.push_back(socket);
    }

    const uint64_t deadline = monotonicNowNs() + kSearchMs * kNsPerMs;
    bool done = sockets.empty();
    while (!done && !cancel.load() && monotonicNowNs() < deadline && found.size() < kMaxFound)
    {
        fd_set set;
        FD_ZERO(&set);
        int highest = 0;
        for (const net::Socket socket : sockets)
        {
            FD_SET(socket, &set);
#if !defined(_WIN32)
            highest = std::max(highest, socket);
#endif
        }
        timeval timeout;
        timeout.tv_sec = 0;
        timeout.tv_usec = 50000;
        if (::select(highest + 1, &set, nullptr, nullptr, &timeout) <= 0)
            continue;
        for (const net::Socket socket : sockets)
        {
            if (!FD_ISSET(socket, &set))
                continue;
            char buffer[2048];
            sockaddr_in from;
            std::memset(&from, 0, sizeof(from));
            socklen_t size = static_cast<socklen_t>(sizeof(from));
            const int count = static_cast<int>(::recvfrom(socket, buffer,
                                                          static_cast<int>(sizeof(buffer)), 0,
                                                          reinterpret_cast<sockaddr*>(&from), &size));
            if (count <= 0)
                continue;
            const std::string answer(buffer, static_cast<size_t>(count));
            Found one;
            one.usn = headerValue(answer, "USN");
            one.location = headerValue(answer, "LOCATION");
            // A device may only speak for itself.
            Url url;
            char sender[INET_ADDRSTRLEN] = {};
            if (!parseUrl(one.location, url) ||
                ::inet_ntop(AF_INET, &from.sin_addr, sender, sizeof(sender)) == nullptr ||
                url.host != sender)
                continue;
            if (std::any_of(found.begin(), found.end(),
                            [&one](const Found& f) { return f.location == one.location; }))
                continue;
            found.push_back(one);
            if (lowered(one.usn).find(lowered(udn)) != std::string::npos)
                done = true;
        }
    }
    for (const net::Socket socket : sockets)
        net::closeSocket(socket);
    return found;
}

std::string unescaped(const std::string& text)
{
    static const std::pair<const char*, char> kEntities[] = {
        {"&lt;", '<'}, {"&gt;", '>'}, {"&quot;", '"'}, {"&apos;", '\''}, {"&amp;", '&'}};
    std::string out;
    for (size_t i = 0; i < text.size();)
    {
        bool replaced = false;
        for (const auto& entity : kEntities)
        {
            const size_t length = std::strlen(entity.first);
            if (text[i] == '&' && text.compare(i, length, entity.first) == 0)
            {
                out += entity.second;
                i += length;
                replaced = true;
                break;
            }
        }
        if (!replaced)
            out += text[i++];
    }
    return out;
}

} // namespace

bool parseUrl(const std::string& text, Url& out)
{
    if (!startsWith(lowered(text.substr(0, 7)), "http://") || text.size() > 1024)
        return false;
    for (const char c : text)
    {
        if (static_cast<unsigned char>(c) <= ' ' || c == 0x7f)
            return false; // nothing that could end a header line
    }
    Url url;
    const size_t slash = text.find('/', 7);
    std::string host = text.substr(7, slash == std::string::npos ? std::string::npos : slash - 7);
    if (slash != std::string::npos)
        url.path = text.substr(slash);
    const size_t colon = host.find(':');
    if (colon != std::string::npos)
    {
        const std::string port = host.substr(colon + 1);
        if (port.empty() || port.size() > 5 ||
            port.find_first_not_of("0123456789") != std::string::npos)
            return false;
        const int value = std::atoi(port.c_str());
        if (value < 1 || value > 65535)
            return false;
        url.port = static_cast<uint16_t>(value);
        host.resize(colon);
    }
    in_addr address;
    if (::inet_pton(AF_INET, host.c_str(), &address) != 1)
        return false;
    url.host = host;
    out = url;
    return true;
}

bool isValidRendererSetting(const std::string& text)
{
    Url url;
    if (parseUrl(text, url))
        return true;
    if (!startsWith(text, "uuid:") || text.size() < 9 || text.size() > 128)
        return false;
    return std::all_of(text.begin(), text.end(), [](char c) {
        return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') ||
               c == '-' || c == '_' || c == ':' || c == '.';
    });
}

std::string xmlEscape(const std::string& text)
{
    std::string out;
    for (const char c : text)
    {
        switch (c)
        {
        case '&':
            out += "&amp;";
            break;
        case '<':
            out += "&lt;";
            break;
        case '>':
            out += "&gt;";
            break;
        case '"':
            out += "&quot;";
            break;
        default:
            out += c;
        }
    }
    return out;
}

bool xmlText(const std::string& xml, const std::string& name, std::string& out, size_t from)
{
    for (size_t open = xml.find('<', from); open != std::string::npos; open = xml.find('<', open + 1))
    {
        const size_t end = xml.find_first_of(" \t\r\n/>", open + 1);
        if (end == std::string::npos)
            return false;
        const size_t colon = xml.find(':', open + 1);
        const size_t start = colon != std::string::npos && colon < end ? colon + 1 : open + 1;
        if (xml.compare(start, end - start, name) != 0 || end == start)
            continue;
        const size_t close = xml.find('>', end);
        if (close == std::string::npos)
            return false;
        out.clear();
        if (xml[close - 1] == '/')
            return true;
        const size_t next = xml.find('<', close + 1);
        if (next == std::string::npos)
            return false;
        out = unescaped(xml.substr(close + 1, next - close - 1));
        return true;
    }
    return false;
}

bool Renderer::describe(const std::string& location, std::string& error)
{
    Url url;
    if (!parseUrl(location, url))
    {
        error = "no usable device address";
        return false;
    }
    int status = 0;
    std::string xml;
    std::string local;
    if (!request(url,
                 "GET " + url.path + " HTTP/1.1\r\nHost: " + url.host + ":" +
                     std::to_string(url.port) + "\r\nConnection: close\r\n\r\n",
                 kDescriptionTimeoutMs, cancel_, status, xml, &local, error))
        return false;

    const std::string wanted = "urn:schemas-upnp-org:service:AVTransport:";
    const size_t service = xml.find(wanted);
    std::string control;
    if (status != 200 || service == std::string::npos ||
        !xmlText(xml, "controlURL", control, service) || control.empty())
    {
        error = url.host + " describes no media renderer";
        return false;
    }

    // A device names itself before it lists its services, so the last name
    // ahead of the service is the renderer's own, also as an embedded device.
    const auto lastBefore = [&xml, service](const char* element) {
        std::string value;
        const std::string tag = std::string("<") + element;
        const size_t at = xml.rfind(tag, service);
        if (at != std::string::npos)
            xmlText(xml, element, value, at);
        return value;
    };

    Url controlUrl = url;
    if (control.find("://") != std::string::npos)
    {
        if (!parseUrl(control, controlUrl) || controlUrl.host != url.host)
        {
            error = url.host + " sends its commands to another device";
            return false;
        }
    }
    else if (control[0] == '/')
        controlUrl.path = control;
    else
        controlUrl.path = url.path.substr(0, url.path.rfind('/') + 1) + control;
    // The path goes into a request line.
    Url checked;
    if (!parseUrl("http://" + controlUrl.host + ":" + std::to_string(controlUrl.port) +
                      controlUrl.path,
                  checked))
    {
        error = url.host + " has no usable control address";
        return false;
    }

    base_ = controlUrl;
    controlPath_ = controlUrl.path;
    const size_t typeEnd = xml.find('<', service);
    serviceType_ = xml.substr(service, typeEnd == std::string::npos ? 0 : typeEnd - service);
    if (serviceType_.size() != wanted.size() + 1) // one digit, and nothing to escape
        serviceType_ = wanted + "1";
    name_ = lastBefore("friendlyName");
    udn_ = lastBefore("UDN");
    localAddress_ = local;
    for (char& c : name_) // it goes into the log
    {
        if (static_cast<unsigned char>(c) < ' ' || c == 0x7f)
            c = ' ';
    }
    name_.resize(std::min<size_t>(name_.size(), 100));
    udn_.resize(std::min<size_t>(udn_.size(), 100));
    return true;
}

bool Renderer::find(const std::string& setting, std::string& error)
{
    forget();
    if (startsWith(setting, "http"))
        return describe(setting, error);

    const std::vector<Found> found = search(setting, cancel_);
    for (const Found& one : found)
    {
        if (lowered(one.usn).find(lowered(setting)) == std::string::npos)
            continue;
        if (describe(one.location, error))
            return true;
    }
    if (cancel_.load())
    {
        error = "cancelled";
        return false;
    }

    // What there is instead, so that the setting can be corrected.
    for (const Found& one : found)
    {
        Renderer other(cancel_);
        std::string ignored;
        if (other.describe(one.location, ignored))
            MULTIROOM_INFO("UPnP renderer on this network: \"%s\" %s", other.name_.c_str(),
                           other.udn_.c_str());
    }
    error = "UPnP renderer " + setting + " was not found on the network";
    return false;
}

bool Renderer::action(const std::string& name, const Arguments& arguments, int timeoutMs,
                      std::string& answer, std::string& error, bool* unreachable) const
{
    if (unreachable != nullptr)
        *unreachable = true;
    if (!isFound())
    {
        error = "no renderer";
        return false;
    }
    std::string body = "<?xml version=\"1.0\" encoding=\"utf-8\"?>"
                       "<s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" "
                       "s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:" +
                       name + " xmlns:u=\"" + serviceType_ + "\"><InstanceID>0</InstanceID>";
    for (const auto& argument : arguments)
        body += "<" + argument.first + ">" + xmlEscape(argument.second) + "</" + argument.first + ">";
    body += "</u:" + name + "></s:Body></s:Envelope>";

    const std::string text = "POST " + controlPath_ + " HTTP/1.1\r\nHost: " + base_.host + ":" +
                             std::to_string(base_.port) +
                             "\r\nContent-Type: text/xml; charset=\"utf-8\"\r\nSOAPACTION: \"" +
                             serviceType_ + "#" + name +
                             "\"\r\nConnection: close\r\nContent-Length: " +
                             std::to_string(body.size()) + "\r\n\r\n" + body;
    int status = 0;
    if (!request(base_, text, timeoutMs, cancel_, status, answer, nullptr, error))
        return false;
    if (unreachable != nullptr)
        *unreachable = false;
    if (status == 200)
        return true;
    std::string reason;
    xmlText(answer, "errorDescription", reason);
    error = name_ + " refused " + name + " (HTTP " + std::to_string(status) +
            (reason.empty() ? "" : ", " + reason.substr(0, 100)) + ")";
    return false;
}

} // namespace upnp
} // namespace multiroom
