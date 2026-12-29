#pragma once

#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif

#include <windows.h>
#include <appmodel.h>
#include <aclapi.h>
#include <bcrypt.h>
#include <sddl.h>

#include <algorithm>
#include <array>
#include <cstdint>
#include <cstring>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace audiopilot::cli_forward {

inline constexpr size_t kMaxRequestBytes = 64u * 1024u;
inline constexpr size_t kMaxResponseBytes = 4u * 1024u * 1024u;
inline constexpr size_t kMaxArgvCount = 256u;
inline constexpr int kExpectedProtocolVersion = 1;
inline constexpr DWORD kConnectTimeoutMs = 1500;
inline constexpr DWORD kWriteTimeoutMs = 10000;
inline constexpr DWORD kDefaultResponseTimeoutMs = 30000;
inline constexpr DWORD kWaitCommandResponseTimeoutMs = 630000;

struct UniqueHandle {
    HANDLE value = INVALID_HANDLE_VALUE;
    UniqueHandle() = default;
    explicit UniqueHandle(HANDLE h) noexcept : value(h) {}
    ~UniqueHandle() { Reset(); }
    UniqueHandle(const UniqueHandle&) = delete;
    UniqueHandle& operator=(const UniqueHandle&) = delete;
    UniqueHandle(UniqueHandle&& other) noexcept : value(other.value) { other.value = INVALID_HANDLE_VALUE; }
    UniqueHandle& operator=(UniqueHandle&& other) noexcept {
        if (this != &other) {
            Reset();
            value = other.value;
            other.value = INVALID_HANDLE_VALUE;
        }
        return *this;
    }
    void Reset(HANDLE h = INVALID_HANDLE_VALUE) noexcept {
        if (value != INVALID_HANDLE_VALUE && value != nullptr) {
            CloseHandle(value);
        }
        value = h;
    }
    bool Valid() const noexcept { return value != INVALID_HANDLE_VALUE && value != nullptr; }
};

inline bool EqualsIgnoreCaseAscii(std::wstring_view a, std::wstring_view b) noexcept {
    if (a.size() != b.size()) return false;
    for (size_t i = 0; i < a.size(); ++i) {
        wchar_t ca = a[i];
        wchar_t cb = b[i];
        if (ca >= L'A' && ca <= L'Z') ca = static_cast<wchar_t>(ca - L'A' + L'a');
        if (cb >= L'A' && cb <= L'Z') cb = static_cast<wchar_t>(cb - L'A' + L'a');
        if (ca != cb) return false;
    }
    return true;
}

inline std::wstring_view TrimAsciiWhitespace(std::wstring_view value) noexcept {
    size_t start = 0;
    size_t end = value.size();
    while (start < end && (value[start] == L' ' || value[start] == L'\t' || value[start] == L'\r' || value[start] == L'\n')) ++start;
    while (end > start && (value[end - 1] == L' ' || value[end - 1] == L'\t' || value[end - 1] == L'\r' || value[end - 1] == L'\n')) --end;
    return value.substr(start, end - start);
}

inline bool WantsJson(const std::vector<std::wstring>& args) noexcept {
    for (const auto& arg : args) {
        if (EqualsIgnoreCaseAscii(TrimAsciiWhitespace(arg), L"--json")) {
            return true;
        }
    }
    return false;
}

inline bool IsLocalOnlyCommand(const std::vector<std::wstring>& args) noexcept {
    if (args.empty()) return true;
    // Explicit language selection is validated by the managed client before dispatch.
    for (const auto& arg : args) {
        if (EqualsIgnoreCaseAscii(TrimAsciiWhitespace(arg), L"--lang")) return true;
    }
    std::wstring_view first = TrimAsciiWhitespace(args[0]);
    if (first.empty()) return true;
    if (EqualsIgnoreCaseAscii(first, L"--help") || EqualsIgnoreCaseAscii(first, L"-h") ||
        EqualsIgnoreCaseAscii(first, L"/?") || EqualsIgnoreCaseAscii(first, L"help") ||
        EqualsIgnoreCaseAscii(first, L"--version") || EqualsIgnoreCaseAscii(first, L"-v") ||
        EqualsIgnoreCaseAscii(first, L"version") || EqualsIgnoreCaseAscii(first, L"completion") ||
        EqualsIgnoreCaseAscii(first, L"watch") || EqualsIgnoreCaseAscii(first, L"internal-docs-sync")) {
        return true;
    }
    if (args.size() >= 2) {
        std::wstring_view second = TrimAsciiWhitespace(args[1]);
        if (EqualsIgnoreCaseAscii(second, L"help") || EqualsIgnoreCaseAscii(second, L"--help") ||
            EqualsIgnoreCaseAscii(second, L"-h")) {
            return true;
        }
        if (EqualsIgnoreCaseAscii(first, L"config") && EqualsIgnoreCaseAscii(second, L"list")) {
            return true;
        }
    }
    return false;
}

inline bool WideToUtf8(std::wstring_view input, std::string& out) {
    out.clear();
    if (input.empty()) return true;
    if (input.size() > static_cast<size_t>(INT_MAX / 4)) return false;
    int needed = WideCharToMultiByte(
        CP_UTF8, WC_ERR_INVALID_CHARS,
        input.data(), static_cast<int>(input.size()),
        nullptr, 0, nullptr, nullptr);
    if (needed <= 0) return false;
    out.resize(static_cast<size_t>(needed));
    int written = WideCharToMultiByte(
        CP_UTF8, WC_ERR_INVALID_CHARS,
        input.data(), static_cast<int>(input.size()),
        out.data(), needed, nullptr, nullptr);
    return written == needed;
}

inline bool Utf8ToWide(std::string_view input, std::wstring& out) {
    out.clear();
    if (input.empty()) return true;
    if (input.size() > static_cast<size_t>(INT_MAX)) return false;
    int needed = MultiByteToWideChar(
        CP_UTF8, 0,
        input.data(), static_cast<int>(input.size()),
        nullptr, 0);
    if (needed <= 0) return false;
    out.resize(static_cast<size_t>(needed));
    int written = MultiByteToWideChar(
        CP_UTF8, 0,
        input.data(), static_cast<int>(input.size()),
        out.data(), needed);
    return written == needed;
}

inline void AppendJsonEscaped(std::string& out, std::string_view value) {
    static constexpr char kHex[] = "0123456789abcdef";
    for (unsigned char ch : value) {
        switch (ch) {
            case '"': out.append("\\\""); break;
            case '\\': out.append("\\\\"); break;
            case '\b': out.append("\\b"); break;
            case '\f': out.append("\\f"); break;
            case '\n': out.append("\\n"); break;
            case '\r': out.append("\\r"); break;
            case '\t': out.append("\\t"); break;
            default:
                if (ch < 0x20) {
                    out.append("\\u00");
                    out.push_back(kHex[(ch >> 4) & 0x0F]);
                    out.push_back(kHex[ch & 0x0F]);
                } else {
                    out.push_back(static_cast<char>(ch));
                }
                break;
        }
    }
}

inline bool WriteUtf8ToStdHandle(DWORD stdHandleId, std::string_view utf8) {
    HANDLE handle = GetStdHandle(stdHandleId);
    if (handle == INVALID_HANDLE_VALUE || handle == nullptr) return true;
    DWORD mode = 0;
    if (GetConsoleMode(handle, &mode)) {
        std::wstring wide;
        if (!Utf8ToWide(utf8, wide)) return false;
        size_t offset = 0;
        while (offset < wide.size()) {
            size_t chunkLen = std::min<size_t>(wide.size() - offset, 32768);
            if (chunkLen > 1 && offset + chunkLen < wide.size()) {
                wchar_t last = wide[offset + chunkLen - 1];
                if (last >= 0xD800 && last <= 0xDBFF) {
                    --chunkLen;
                }
            }
            DWORD written = 0;
            if (!WriteConsoleW(handle, wide.data() + offset, static_cast<DWORD>(chunkLen), &written, nullptr) || written == 0) {
                return false;
            }
            offset += written;
        }
        return true;
    }

    size_t offset = 0;
    while (offset < utf8.size()) {
        DWORD chunk = static_cast<DWORD>(std::min<size_t>(utf8.size() - offset, 65536));
        DWORD written = 0;
        if (!WriteFile(handle, utf8.data() + offset, chunk, &written, nullptr) || written == 0) {
            return false;
        }
        offset += written;
    }
    return true;
}

inline void WriteCliError(bool wantsJson, int exitCode, std::string_view code, std::string_view message) {
    if (wantsJson) {
        std::string json = "{\"schemaVersion\":\"1.0.0\",\"ok\":false,\"data\":null,\"error\":{\"code\":\"";
        AppendJsonEscaped(json, code);
        json.append("\",\"message\":\"");
        AppendJsonEscaped(json, message);
        json.append("\",\"exitCode\":");
        json.append(std::to_string(exitCode));
        json.append("}}\r\n");
        (void)WriteUtf8ToStdHandle(STD_OUTPUT_HANDLE, json);
        return;
    }
    std::string text = "[diag-code:";
    text.append(code);
    text.append("] ");
    text.append(message);
    text.append("\r\n");
    (void)WriteUtf8ToStdHandle(STD_ERROR_HANDLE, text);
}

inline void WriteOutputDeliveryFailedError(bool wantsJson, int commandExitCode) {
    std::string message = "Command finished with exit code ";
    message.append(std::to_string(commandExitCode));
    message.append(", but its output could not be delivered. Check current state before retrying.");
    if (wantsJson) {
        std::string json = "{\"schemaVersion\":\"1.0.0\",\"ok\":false,\"data\":{\"executionCompleted\":true,\"commandExitCode\":";
        json.append(std::to_string(commandExitCode));
        json.append("},\"error\":{\"code\":\"output-delivery-failed\",\"message\":\"");
        AppendJsonEscaped(json, message);
        json.append("\",\"exitCode\":8}}\r\n");
        (void)WriteUtf8ToStdHandle(STD_ERROR_HANDLE, json);
        return;
    }
    std::string text = "[diag-code:output-delivery-failed] ";
    text.append(message);
    text.append("\r\n");
    (void)WriteUtf8ToStdHandle(STD_ERROR_HANDLE, text);
}

inline bool ComputeSha256HexUpper(std::string_view input, std::wstring& outHex) {
    outHex.clear();
    BCRYPT_ALG_HANDLE alg = nullptr;
    BCRYPT_HASH_HANDLE hash = nullptr;
    NTSTATUS status = BCryptOpenAlgorithmProvider(&alg, BCRYPT_SHA256_ALGORITHM, nullptr, 0);
    if (status < 0) return false;

    std::array<unsigned char, 32> digest{};
    bool ok = false;
    status = BCryptCreateHash(alg, &hash, nullptr, 0, nullptr, 0, 0);
    if (status >= 0) {
        status = BCryptHashData(
            hash,
            reinterpret_cast<PUCHAR>(const_cast<char*>(input.data())),
            static_cast<ULONG>(input.size()),
            0);
        if (status >= 0) {
            status = BCryptFinishHash(hash, digest.data(), static_cast<ULONG>(digest.size()), 0);
            ok = (status >= 0);
        }
        BCryptDestroyHash(hash);
    }
    BCryptCloseAlgorithmProvider(alg, 0);
    if (!ok) return false;

    static constexpr wchar_t kHex[] = L"0123456789ABCDEF";
    outHex.reserve(64);
    for (unsigned char b : digest) {
        outHex.push_back(kHex[(b >> 4) & 0x0F]);
        outHex.push_back(kHex[b & 0x0F]);
    }
    return true;
}

inline bool TryResolveDiagnosticInstanceName(std::wstring& instanceName) {
    wchar_t buffer[128]{};
    SetLastError(ERROR_SUCCESS);
    DWORD len = GetEnvironmentVariableW(L"AUDIOPILOT_DIAGNOSTIC_SESSION", buffer, static_cast<DWORD>(std::size(buffer)));
    if (len == 0) {
        if (GetLastError() == ERROR_ENVVAR_NOT_FOUND) {
            instanceName = L"AudioPilot";
            return true;
        }
        // Explicitly set to empty string -> malformed, let managed DiagnosticSession fail closed.
        return false;
    }
    if (len != 32) {
        // Malformed GUID (must be 32 hex digits in N format) -> let managed CLI fail closed.
        return false;
    }
    std::wstring lower;
    lower.reserve(32);
    bool anyNonZero = false;
    for (DWORD i = 0; i < 32; ++i) {
        wchar_t ch = buffer[i];
        if (ch >= L'0' && ch <= L'9') {
            if (ch != L'0') anyNonZero = true;
            lower.push_back(ch);
        } else if (ch >= L'a' && ch <= L'f') {
            anyNonZero = true;
            lower.push_back(ch);
        } else if (ch >= L'A' && ch <= L'F') {
            anyNonZero = true;
            lower.push_back(static_cast<wchar_t>(ch - L'A' + L'a'));
        } else {
            return false;
        }
    }
    if (!anyNonZero) return false;
    instanceName = L"AudioPilot.Diagnostics." + lower;
    return true;
}

struct CurrentUserScope {
    std::vector<unsigned char> ownerSidBytes;
    DWORD sessionId = 0;
    std::wstring mutexName;
    std::wstring pipePath;
};

inline bool TryBuildCurrentUserScope(CurrentUserScope& scope) {
    std::wstring instanceName;
    if (!TryResolveDiagnosticInstanceName(instanceName)) return false;

    // Match DiagnosticSession.InstanceName. A packaged CLI must never forward to the
    // standalone app, even if the latter already owns the user's activation pipe.
    wchar_t family[PACKAGE_FAMILY_NAME_MAX_LENGTH + 1]{};
    UINT32 length = static_cast<UINT32>(std::size(family));
    const LONG status = GetCurrentPackageFamilyName(&length, family);
    if (status == ERROR_SUCCESS && length > 1 && length <= std::size(family)) {
        instanceName.append(L".MSIX.").append(family, length - 1);
    } else if (status != APPMODEL_ERROR_NO_PACKAGE) {
        return false;
    }

    if (!ProcessIdToSessionId(GetCurrentProcessId(), &scope.sessionId)) return false;

    // Query TokenUser for SingleInstanceScope pipe/mutex naming (matches SingleInstanceScope.cs).
    DWORD tokenSize = 0;
    (void)GetTokenInformation(GetCurrentProcessToken(), TokenUser, nullptr, 0, &tokenSize);
    if (GetLastError() != ERROR_INSUFFICIENT_BUFFER || tokenSize == 0) return false;

    std::vector<unsigned char> tokenBuf(tokenSize);
    if (!GetTokenInformation(GetCurrentProcessToken(), TokenUser, tokenBuf.data(), tokenSize, &tokenSize)) return false;
    PSID userSid = reinterpret_cast<PTOKEN_USER>(tokenBuf.data())->User.Sid;
    if (!IsValidSid(userSid)) return false;

    // Query TokenOwner for pipe ownership verification (matches .NET PipeOptions.CurrentUserOnly in both
    // elevated and unelevated contexts, preventing unelevated pipe spoofing against an elevated CLI).
    DWORD ownerTokenSize = 0;
    (void)GetTokenInformation(GetCurrentProcessToken(), TokenOwner, nullptr, 0, &ownerTokenSize);
    if (GetLastError() != ERROR_INSUFFICIENT_BUFFER || ownerTokenSize == 0) return false;

    std::vector<unsigned char> ownerTokenBuf(ownerTokenSize);
    if (!GetTokenInformation(GetCurrentProcessToken(), TokenOwner, ownerTokenBuf.data(), ownerTokenSize, &ownerTokenSize)) return false;
    PSID expectedOwnerSid = reinterpret_cast<PTOKEN_OWNER>(ownerTokenBuf.data())->Owner;
    if (!IsValidSid(expectedOwnerSid)) return false;

    DWORD ownerSidLen = GetLengthSid(expectedOwnerSid);
    scope.ownerSidBytes.assign(
        reinterpret_cast<unsigned char*>(expectedOwnerSid),
        reinterpret_cast<unsigned char*>(expectedOwnerSid) + ownerSidLen);

    LPWSTR sidStr = nullptr;
    if (!ConvertSidToStringSidW(userSid, &sidStr) || sidStr == nullptr) return false;
    std::wstring sidWide(sidStr);
    LocalFree(sidStr);

    std::string sidUtf8;
    if (!WideToUtf8(sidWide, sidUtf8)) return false;

    std::wstring sidHash;
    if (!ComputeSha256HexUpper(sidUtf8, sidHash)) return false;

    std::wstring qualified = instanceName + L"." + sidHash + L"." + std::to_wstring(scope.sessionId);
    scope.mutexName = qualified;
    scope.pipePath = L"\\\\.\\pipe\\" + qualified + L".Activation";
    return true;
}

inline bool VerifyPipeOwnerMatchesCurrentUser(HANDLE pipe, const std::vector<unsigned char>& currentUserSid) {
    PSID ownerSid = nullptr;
    PSECURITY_DESCRIPTOR sd = nullptr;
    DWORD err = GetSecurityInfo(
        pipe,
        SE_KERNEL_OBJECT,
        OWNER_SECURITY_INFORMATION,
        &ownerSid,
        nullptr,
        nullptr,
        nullptr,
        &sd);
    if (err != ERROR_SUCCESS || sd == nullptr) {
        if (sd != nullptr) LocalFree(sd);
        return false;
    }
    bool equal = ownerSid != nullptr && IsValidSid(ownerSid) &&
        EqualSid(ownerSid, const_cast<unsigned char*>(currentUserSid.data())) != FALSE;
    LocalFree(sd);
    return equal;
}

inline bool WriteAllOverlapped(HANDLE pipe, HANDLE ioEvent, const void* data, size_t size, DWORD timeoutMs) {
    const unsigned char* ptr = static_cast<const unsigned char*>(data);
    size_t offset = 0;
    ULONGLONG deadline = GetTickCount64() + timeoutMs;
    while (offset < size) {
        ULONGLONG now = GetTickCount64();
        if (now >= deadline) return false;
        DWORD remaining = static_cast<DWORD>(std::min<ULONGLONG>(deadline - now, MAXDWORD - 1));
        DWORD chunk = static_cast<DWORD>(std::min<size_t>(size - offset, 65536));
        ResetEvent(ioEvent);
        OVERLAPPED ov{};
        ov.hEvent = ioEvent;
        DWORD written = 0;
        BOOL ok = WriteFile(pipe, ptr + offset, chunk, &written, &ov);
        if (!ok) {
            if (GetLastError() != ERROR_IO_PENDING) return false;
            DWORD wait = WaitForSingleObject(ioEvent, remaining);
            if (wait != WAIT_OBJECT_0) {
                CancelIoEx(pipe, &ov);
                (void)GetOverlappedResult(pipe, &ov, &written, TRUE);
                return false;
            }
            if (!GetOverlappedResult(pipe, &ov, &written, FALSE)) return false;
        }
        if (written == 0) return false;
        offset += written;
    }
    return true;
}

inline bool ReadExactOverlapped(HANDLE pipe, HANDLE ioEvent, void* data, size_t size, ULONGLONG deadline) {
    unsigned char* ptr = static_cast<unsigned char*>(data);
    size_t offset = 0;
    while (offset < size) {
        ULONGLONG now = GetTickCount64();
        if (now >= deadline) return false;
        DWORD remaining = static_cast<DWORD>(std::min<ULONGLONG>(deadline - now, MAXDWORD - 1));
        DWORD chunk = static_cast<DWORD>(std::min<size_t>(size - offset, 65536));
        ResetEvent(ioEvent);
        OVERLAPPED ov{};
        ov.hEvent = ioEvent;
        DWORD readBytes = 0;
        BOOL ok = ReadFile(pipe, ptr + offset, chunk, &readBytes, &ov);
        if (!ok) {
            DWORD err = GetLastError();
            if (err != ERROR_IO_PENDING) return false;
            DWORD wait = WaitForSingleObject(ioEvent, remaining);
            if (wait != WAIT_OBJECT_0) {
                CancelIoEx(pipe, &ov);
                (void)GetOverlappedResult(pipe, &ov, &readBytes, TRUE);
                return false;
            }
            if (!GetOverlappedResult(pipe, &ov, &readBytes, FALSE)) return false;
        }
        if (readBytes == 0) return false;
        offset += readBytes;
    }
    return true;
}

struct PipeCommandResponse {
    bool hasExitCode = false;
    int exitCode = 0;
    bool hasProtocolVersion = false;
    int protocolVersion = 0;
    std::optional<std::string> output;
    std::optional<std::string> errorCode;
    std::optional<std::string> errorMessage;
};

namespace detail {

inline void AppendUtf8CodePoint(std::string& out, uint32_t cp) {
    if (cp <= 0x7F) {
        out.push_back(static_cast<char>(cp));
    } else if (cp <= 0x7FF) {
        out.push_back(static_cast<char>(0xC0 | ((cp >> 6) & 0x1F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp <= 0xFFFF) {
        out.push_back(static_cast<char>(0xE0 | ((cp >> 12) & 0x0F)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp <= 0x10FFFF) {
        out.push_back(static_cast<char>(0xF0 | ((cp >> 18) & 0x07)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 12) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    }
}

class ResponseJsonParser {
public:
    explicit ResponseJsonParser(std::string_view text) noexcept : text_(text) {}

    bool Parse(PipeCommandResponse& result) {
        // ParseString copies unescaped bytes directly, including for redirected output.
        // Validate the bounded frame without allocating a UTF-16 copy.
        if (text_.empty() || text_.size() > kMaxResponseBytes ||
            !MultiByteToWideChar(CP_UTF8, MB_ERR_INVALID_CHARS, text_.data(), static_cast<int>(text_.size()), nullptr, 0))
            return false;
        SkipWs();
        if (!Consume('{')) return false;
        SkipWs();
        if (Consume('}')) {
            SkipWs();
            return pos_ == text_.size();
        }
        bool seenExitCode = false;
        bool seenProtocolVersion = false;
        bool seenOutput = false;
        bool seenErrorCode = false;
        bool seenErrorMessage = false;
        for (;;) {
            SkipWs();
            std::string key;
            if (!ParseString(key)) return false;
            SkipWs();
            if (!Consume(':')) return false;
            SkipWs();
            if (key == "exitCode") {
                if (seenExitCode) return false;
                seenExitCode = true;
                int v = 0;
                if (!ParseInt(v)) return false;
                result.hasExitCode = true;
                result.exitCode = v;
            } else if (key == "protocolVersion") {
                if (seenProtocolVersion) return false;
                seenProtocolVersion = true;
                int v = 0;
                if (!ParseInt(v)) return false;
                result.hasProtocolVersion = true;
                result.protocolVersion = v;
            } else if (key == "output") {
                if (seenOutput) return false;
                seenOutput = true;
                if (!ParseNullableString(result.output)) return false;
            } else if (key == "errorCode") {
                if (seenErrorCode) return false;
                seenErrorCode = true;
                if (!ParseNullableString(result.errorCode)) return false;
            } else if (key == "errorMessage") {
                if (seenErrorMessage) return false;
                seenErrorMessage = true;
                if (!ParseNullableString(result.errorMessage)) return false;
            } else {
                if (!SkipValue(0)) return false;
            }
            SkipWs();
            if (Consume(',')) continue;
            if (Consume('}')) break;
            return false;
        }
        SkipWs();
        return pos_ == text_.size();
    }

private:
    void SkipWs() noexcept {
        while (pos_ < text_.size()) {
            char c = text_[pos_];
            if (c == ' ' || c == '\t' || c == '\r' || c == '\n') ++pos_;
            else break;
        }
    }

    bool Consume(char expected) noexcept {
        if (pos_ < text_.size() && text_[pos_] == expected) {
            ++pos_;
            return true;
        }
        return false;
    }

    bool ParseHex4(uint32_t& out) noexcept {
        if (pos_ + 4 > text_.size()) return false;
        uint32_t val = 0;
        for (int i = 0; i < 4; ++i) {
            char c = text_[pos_++];
            val <<= 4;
            if (c >= '0' && c <= '9') val |= static_cast<uint32_t>(c - '0');
            else if (c >= 'a' && c <= 'f') val |= static_cast<uint32_t>(c - 'a' + 10);
            else if (c >= 'A' && c <= 'F') val |= static_cast<uint32_t>(c - 'A' + 10);
            else return false;
        }
        out = val;
        return true;
    }

    bool ParseString(std::string& out) {
        if (!Consume('"')) return false;
        out.clear();
        while (pos_ < text_.size()) {
            unsigned char c = static_cast<unsigned char>(text_[pos_++]);
            if (c == '"') return true;
            if (c < 0x20) return false;
            if (c != '\\') {
                out.push_back(static_cast<char>(c));
                continue;
            }
            if (pos_ >= text_.size()) return false;
            char esc = text_[pos_++];
            switch (esc) {
                case '"': out.push_back('"'); break;
                case '\\': out.push_back('\\'); break;
                case '/': out.push_back('/'); break;
                case 'b': out.push_back('\b'); break;
                case 'f': out.push_back('\f'); break;
                case 'n': out.push_back('\n'); break;
                case 'r': out.push_back('\r'); break;
                case 't': out.push_back('\t'); break;
                case 'u': {
                    uint32_t code = 0;
                    if (!ParseHex4(code)) return false;
                    if (code >= 0xD800 && code <= 0xDBFF) {
                        if (pos_ + 2 > text_.size() || text_[pos_] != '\\' || text_[pos_ + 1] != 'u') return false;
                        pos_ += 2;
                        uint32_t low = 0;
                        if (!ParseHex4(low) || low < 0xDC00 || low > 0xDFFF) return false;
                        uint32_t cp = 0x10000u + (((code - 0xD800u) << 10) | (low - 0xDC00u));
                        AppendUtf8CodePoint(out, cp);
                    } else if (code >= 0xDC00 && code <= 0xDFFF) {
                        return false;
                    } else {
                        AppendUtf8CodePoint(out, code);
                    }
                    break;
                }
                default:
                    return false;
            }
        }
        return false;
    }

    bool ParseNullableString(std::optional<std::string>& out) {
        if (pos_ + 4 <= text_.size() && text_.substr(pos_, 4) == "null") {
            pos_ += 4;
            out.reset();
            return true;
        }
        std::string s;
        if (!ParseString(s)) return false;
        out = std::move(s);
        return true;
    }

    bool ParseInt(int& out) noexcept {
        bool neg = Consume('-');
        if (pos_ >= text_.size() || text_[pos_] < '0' || text_[pos_] > '9') return false;
        int64_t val = 0;
        while (pos_ < text_.size() && text_[pos_] >= '0' && text_[pos_] <= '9') {
            val = val * 10 + (text_[pos_++] - '0');
            if (val > 2147483648LL) return false;
        }
        if (neg) val = -val;
        if (val < INT_MIN || val > INT_MAX) return false;
        out = static_cast<int>(val);
        return true;
    }

    bool SkipValue(int depth) {
        if (depth > 16) return false;
        SkipWs();
        if (pos_ >= text_.size()) return false;
        char c = text_[pos_];
        if (c == '"') {
            std::string dummy;
            return ParseString(dummy);
        }
        if (c == '{') {
            ++pos_;
            SkipWs();
            if (Consume('}')) return true;
            for (;;) {
                SkipWs();
                std::string k;
                if (!ParseString(k)) return false;
                SkipWs();
                if (!Consume(':')) return false;
                if (!SkipValue(depth + 1)) return false;
                SkipWs();
                if (Consume(',')) continue;
                return Consume('}');
            }
        }
        if (c == '[') {
            ++pos_;
            SkipWs();
            if (Consume(']')) return true;
            for (;;) {
                if (!SkipValue(depth + 1)) return false;
                SkipWs();
                if (Consume(',')) continue;
                return Consume(']');
            }
        }
        if (pos_ + 4 <= text_.size() && text_.substr(pos_, 4) == "true") { pos_ += 4; return true; }
        if (pos_ + 5 <= text_.size() && text_.substr(pos_, 5) == "false") { pos_ += 5; return true; }
        if (pos_ + 4 <= text_.size() && text_.substr(pos_, 4) == "null") { pos_ += 4; return true; }
        if (c == '-' || (c >= '0' && c <= '9')) {
            if (c == '-') ++pos_;
            if (pos_ >= text_.size() || text_[pos_] < '0' || text_[pos_] > '9') return false;
            while (pos_ < text_.size() && text_[pos_] >= '0' && text_[pos_] <= '9') ++pos_;
            if (Consume('.')) {
                if (pos_ >= text_.size() || text_[pos_] < '0' || text_[pos_] > '9') return false;
                while (pos_ < text_.size() && text_[pos_] >= '0' && text_[pos_] <= '9') ++pos_;
            }
            if (pos_ < text_.size() && (text_[pos_] == 'e' || text_[pos_] == 'E')) {
                ++pos_;
                if (pos_ < text_.size() && (text_[pos_] == '+' || text_[pos_] == '-')) ++pos_;
                if (pos_ >= text_.size() || text_[pos_] < '0' || text_[pos_] > '9') return false;
                while (pos_ < text_.size() && text_[pos_] >= '0' && text_[pos_] <= '9') ++pos_;
            }
            return true;
        }
        return false;
    }

    std::string_view text_;
    size_t pos_ = 0;
};

}  // namespace detail

inline bool IsWhitespaceOnly(std::string_view value) noexcept {
    for (unsigned char ch : value) {
        if (ch != ' ' && ch != '\t' && ch != '\r' && ch != '\n') return false;
    }
    return true;
}

inline void TryAllowForegroundForShow(HANDLE pipe) {
    ULONG serverPid = 0;
    if (!GetNamedPipeServerProcessId(pipe, &serverPid) || serverPid == 0) return;
    HMODULE user32 = LoadLibraryExW(L"user32.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    if (!user32) return;
    using AllowSetForegroundWindowFn = BOOL(WINAPI*)(DWORD);
    auto allowFn = reinterpret_cast<AllowSetForegroundWindowFn>(GetProcAddress(user32, "AllowSetForegroundWindow"));
    if (allowFn) {
        (void)allowFn(static_cast<DWORD>(serverPid));
    }
    FreeLibrary(user32);
}

inline bool TryBuildArgvPayload(const std::vector<std::wstring>& args, std::string& payload) {
    DWORD cwdLen = GetCurrentDirectoryW(0, nullptr);
    if (cwdLen == 0) return false;
    std::wstring cwd(cwdLen, L'\0');
    DWORD written = GetCurrentDirectoryW(cwdLen, cwd.data());
    if (written == 0 || written >= cwdLen) return false;
    cwd.resize(written);

    std::string cwdUtf8;
    if (!WideToUtf8(cwd, cwdUtf8)) return false;

    payload.clear();
    payload.reserve(256);
    payload.append("{\"kind\":\"cli-argv\",\"protocolVersion\":1,\"args\":[");
    std::string argUtf8;
    for (size_t i = 0; i < args.size(); ++i) {
        if (i > 0) payload.push_back(',');
        if (!WideToUtf8(args[i], argUtf8)) return false;
        payload.push_back('"');
        AppendJsonEscaped(payload, argUtf8);
        payload.push_back('"');
        if (payload.size() > kMaxRequestBytes) return false;
    }
    payload.append("]");
    DWORD mode;
    if (!WantsJson(args) && GetConsoleMode(GetStdHandle(STD_OUTPUT_HANDLE), &mode) &&
        GetConsoleMode(GetStdHandle(STD_ERROR_HANDLE), &mode)) {
        payload.append(",\"language\":\"App\"");
    }
    payload.append(",\"workingDirectory\":\"");
    AppendJsonEscaped(payload, cwdUtf8);
    payload.append("\"}");
    return payload.size() <= kMaxRequestBytes;
}

// Attempts to forward a CLI invocation directly to a running AudioPilot GUI instance over its
// user-scoped named pipe without booting .NET. Returns true when handled (exitCode is final);
// returns false to fall back seamlessly to the managed CLI host (headless, local-only commands,
// syntax errors, or unreachable instance before submission).
inline bool TryForwardCliOverPipe(const std::vector<std::wstring>& args, int& exitCode) {
    if (args.empty() || args.size() > kMaxArgvCount || IsLocalOnlyCommand(args)) {
        return false;
    }

    CurrentUserScope scope;
    if (!TryBuildCurrentUserScope(scope)) {
        return false;
    }

    // Fast zero-leak probe: if no running instance owns the mutex, fall back to headless immediately.
    UniqueHandle existingMutex(OpenMutexW(SYNCHRONIZE, FALSE, scope.mutexName.c_str()));
    if (!existingMutex.Valid()) {
        return false;
    }
    existingMutex.Reset();

    std::string payload;
    if (!TryBuildArgvPayload(args, payload)) {
        return false;
    }

    UniqueHandle pipe;
    ULONGLONG connectDeadline = GetTickCount64() + kConnectTimeoutMs;
    for (;;) {
        HANDLE h = CreateFileW(
            scope.pipePath.c_str(),
            GENERIC_READ | GENERIC_WRITE,
            0,
            nullptr,
            OPEN_EXISTING,
            FILE_FLAG_OVERLAPPED | SECURITY_SQOS_PRESENT | SECURITY_IDENTIFICATION,
            nullptr);
        if (h != INVALID_HANDLE_VALUE) {
            pipe.Reset(h);
            break;
        }
        DWORD err = GetLastError();
        if (err != ERROR_PIPE_BUSY) {
            return false;
        }
        ULONGLONG now = GetTickCount64();
        if (now >= connectDeadline) {
            return false;
        }
        DWORD waitMs = static_cast<DWORD>(std::min<ULONGLONG>(connectDeadline - now, 250));
        if (!WaitNamedPipeW(scope.pipePath.c_str(), waitMs)) {
            if (GetLastError() != ERROR_SEM_TIMEOUT) {
                return false;
            }
        }
    }

    ULONG sessionId = 0;
    if (!GetNamedPipeServerSessionId(pipe.value, &sessionId) || sessionId != scope.sessionId) {
        // A connected peer failed session verification. Do not retry through the managed host.
        WriteCliError(
            WantsJson(args),
            4,
            "ui-host-session-unverified",
            "Could not verify that AudioPilot is in this Windows session. No command was sent.");
        exitCode = 4;
        return true;
    }
    if (!VerifyPipeOwnerMatchesCurrentUser(pipe.value, scope.ownerSidBytes)) {
        return false;
    }

    std::wstring_view firstArg = TrimAsciiWhitespace(args[0]);
    if (EqualsIgnoreCaseAscii(firstArg, L"show")) {
        TryAllowForegroundForShow(pipe.value);
    }

    UniqueHandle ioEvent(CreateEventW(nullptr, TRUE, FALSE, nullptr));
    if (!ioEvent.Valid()) {
        return false;
    }

    // Build single 4-byte LE length + payload buffer and write atomically.
    std::vector<unsigned char> frame(sizeof(uint32_t) + payload.size());
    uint32_t payloadLen = static_cast<uint32_t>(payload.size());
    std::memcpy(frame.data(), &payloadLen, sizeof(uint32_t));
    std::memcpy(frame.data() + sizeof(uint32_t), payload.data(), payload.size());

    bool wantsJson = WantsJson(args);
    if (!WriteAllOverlapped(pipe.value, ioEvent.value, frame.data(), frame.size(), kWriteTimeoutMs)) {
        // Request may have partially/fully reached the server; never double-execute in managed CLI.
        WriteCliError(
            wantsJson,
            4,
            "ui-host-outcome-unknown",
            "The request may have reached AudioPilot, but no result was received. Its outcome is unknown; check current state before retrying.");
        exitCode = 4;
        return true;
    }

    DWORD responseTimeoutMs = EqualsIgnoreCaseAscii(firstArg, L"wait")
        ? kWaitCommandResponseTimeoutMs
        : kDefaultResponseTimeoutMs;
    ULONGLONG readDeadline = GetTickCount64() + responseTimeoutMs;

    uint32_t responseLen = 0;
    if (!ReadExactOverlapped(pipe.value, ioEvent.value, &responseLen, sizeof(uint32_t), readDeadline)) {
        WriteCliError(
            wantsJson,
            4,
            "ui-host-outcome-unknown",
            "The request may have reached AudioPilot, but no result was received. Its outcome is unknown; check current state before retrying.");
        exitCode = 4;
        return true;
    }

    if (responseLen == 0 || responseLen > kMaxResponseBytes) {
        WriteCliError(
            wantsJson,
            4,
            "ui-host-invalid-response",
            "The running AudioPilot UI host returned an invalid forwarding response.");
        exitCode = 4;
        return true;
    }

    std::string responseBytes(responseLen, '\0');
    if (!ReadExactOverlapped(pipe.value, ioEvent.value, responseBytes.data(), responseLen, readDeadline)) {
        WriteCliError(
            wantsJson,
            4,
            "ui-host-outcome-unknown",
            "The request may have reached AudioPilot, but no result was received. Its outcome is unknown; check current state before retrying.");
        exitCode = 4;
        return true;
    }

    PipeCommandResponse response;
    detail::ResponseJsonParser parser(responseBytes);
    if (!parser.Parse(response) || !response.hasExitCode || !response.hasProtocolVersion) {
        WriteCliError(
            wantsJson,
            4,
            "ui-host-invalid-response",
            "The running AudioPilot UI host returned an invalid forwarding response.");
        exitCode = 4;
        return true;
    }

    if (response.protocolVersion != kExpectedProtocolVersion || response.errorCode == "forwarded-protocol-mismatch") {
        std::string_view mismatchMessage = "The running AudioPilot instance uses an incompatible CLI forwarding protocol.";
        if (response.errorMessage.has_value() && !IsWhitespaceOnly(*response.errorMessage)) {
            mismatchMessage = *response.errorMessage;
        } else if (response.output.has_value() && !IsWhitespaceOnly(*response.output)) {
            mismatchMessage = *response.output;
        }
        WriteCliError(
            wantsJson,
            6,
            "forwarded-protocol-mismatch",
            mismatchMessage);
        exitCode = 6;
        return true;
    }

    if (response.errorCode == "cli-argv-fallback") {
        // Only an explicit handoff allows the managed host to handle local commands or report usage errors.
        return false;
    }

    bool hasOutput = response.output.has_value() && !IsWhitespaceOnly(*response.output);
    if (response.exitCode != 0 && response.errorCode.has_value() && !IsWhitespaceOnly(*response.errorCode) && !hasOutput) {
        std::string_view message = (response.errorMessage.has_value() && !IsWhitespaceOnly(*response.errorMessage))
            ? std::string_view(*response.errorMessage)
            : std::string_view("Forwarded command failed.");
        WriteCliError(wantsJson, response.exitCode, *response.errorCode, message);
        exitCode = response.exitCode;
        return true;
    }

    if (hasOutput) {
        DWORD targetHandle = (!wantsJson && response.exitCode != 0) ? STD_ERROR_HANDLE : STD_OUTPUT_HANDLE;
        std::string& line = *response.output;
        line.append("\r\n");
        if (!WriteUtf8ToStdHandle(targetHandle, line)) {
            WriteOutputDeliveryFailedError(wantsJson, response.exitCode);
            exitCode = 8;
            return true;
        }
    }

    exitCode = response.exitCode;
    return true;
}

}  // namespace audiopilot::cli_forward
