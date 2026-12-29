#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <wincrypt.h>
#include <msi.h>
#include <msiquery.h>
#include <shellapi.h>
#include <shlobj.h>
#include <shobjidl.h>
#include <taskschd.h>
#include <wrl/client.h>
#include <string>
#include <vector>
#include <algorithm>
#include <cwctype>
#include <stdexcept>
#include <cstring>

// MSI looks up undecorated entry points; x86 __stdcall exports otherwise include @4.
#ifdef _M_IX86
#pragma comment(linker, "/EXPORT:ValidateDataFolder=_ValidateDataFolder@4")
#pragma comment(linker, "/EXPORT:RecordDataFolderOwnership=_RecordDataFolderOwnership@4")
#pragma comment(linker, "/EXPORT:CleanupOwnedStartup=_CleanupOwnedStartup@4")
#pragma comment(linker, "/EXPORT:CleanupLocalState=_CleanupLocalState@4")
#endif

using Microsoft::WRL::ComPtr;
namespace {
const wchar_t* RegistryPath = L"Software\\Haanuwaa\\AudioPilot";
const wchar_t* MarkerName = L".audiopilot-data-owner";
const char* MarkerText = "AudioPilot data directory\n8D18A00C-7CC8-487B-A462-7D3252139D72\n";

std::wstring Property(MSIHANDLE session, const wchar_t* name) {
    DWORD size = 0;
    wchar_t empty = L'\0';
    MsiGetPropertyW(session, name, &empty, &size);
    std::vector<wchar_t> value(static_cast<size_t>(size) + 1);
    ++size;
    if (MsiGetPropertyW(session, name, value.data(), &size) != ERROR_SUCCESS)
        throw std::runtime_error("MSI property read failed");
    return value.data();
}

void Message(MSIHANDLE session, const std::wstring& text) {
    MSIHANDLE record = MsiCreateRecord(0);
    MsiRecordSetStringW(record, 0, text.c_str());
    MsiProcessMessage(session, INSTALLMESSAGE_INFO, record);
    MsiCloseHandle(record);
}

void ReportInvalidDataFolder(MSIHANDLE session) {
    // Keep field 0 empty so Windows Installer resolves the localized Error table entry in Package.wxs.
    MSIHANDLE record = MsiCreateRecord(1);
    if (!record) return;
    if (MsiRecordSetInteger(record, 1, 25001) == ERROR_SUCCESS)
        MsiProcessMessage(session, INSTALLMESSAGE_ERROR, record);
    MsiCloseHandle(record);
}

std::wstring Normalize(const std::wstring& input) {
    if (input.size() < 3 || !iswalpha(input[0]) || input[1] != L':' ||
        (input[2] != L'\\' && input[2] != L'/') || input.find(L'\0') != std::wstring::npos)
        return {};
    for (size_t start = 3; start < input.size();) {
        size_t end = input.find_first_of(L"\\/", start);
        if (end == std::wstring::npos) end = input.size();
        if (end > start && (input[end - 1] == L'.' || input[end - 1] == L' ')) return {};
        start = end + 1;
    }
    DWORD size = GetFullPathNameW(input.c_str(), 0, nullptr, nullptr);
    if (!size) return {};
    std::vector<wchar_t> value(size);
    if (!GetFullPathNameW(input.c_str(), size, value.data(), nullptr)) return {};
    std::wstring path(value.data());
    while (path.size() > 3 && (path.back() == L'\\' || path.back() == L'/')) path.pop_back();
    if (path.find(L':', 2) != std::wstring::npos) return {};
    return path;
}

bool Equal(const std::wstring& a, const std::wstring& b) {
    return !a.empty() && !b.empty() && CompareStringOrdinal(a.c_str(), -1, b.c_str(), -1, TRUE) == CSTR_EQUAL;
}

bool Contains(const std::wstring& parent, const std::wstring& child) {
    return Equal(parent, child) || (!parent.empty() && child.size() > parent.size() && (parent.back() == L'\\' || child[parent.size()] == L'\\') &&
        CompareStringOrdinal(parent.c_str(), static_cast<int>(parent.size()), child.c_str(), static_cast<int>(parent.size()), TRUE) == CSTR_EQUAL);
}

std::wstring Known(REFKNOWNFOLDERID id) {
    PWSTR raw = nullptr;
    if (FAILED(SHGetKnownFolderPath(id, 0, nullptr, &raw))) return {};
    std::wstring value = Normalize(raw);
    CoTaskMemFree(raw);
    return value;
}

bool HasRedirectedAncestor(std::wstring path) {
    while (path.size() > 3) {
        DWORD attributes = GetFileAttributesW(path.c_str());
        if (attributes != INVALID_FILE_ATTRIBUTES && (attributes & FILE_ATTRIBUTE_REPARSE_POINT)) return true;
        path.resize(path.find_last_of(L'\\'));
    }
    return false;
}

bool SafeDataPath(const std::wstring& path, const std::wstring& install) {
    if (path.size() <= 3 || HasRedirectedAncestor(path) || (!install.empty() && (Contains(path, install) || Contains(install, path)))) return false;
    const KNOWNFOLDERID protectedFolders[] = { FOLDERID_Profile, FOLDERID_RoamingAppData, FOLDERID_LocalAppData,
        FOLDERID_Desktop, FOLDERID_Documents, FOLDERID_Downloads, FOLDERID_Pictures, FOLDERID_Music,
        FOLDERID_Videos, FOLDERID_StartMenu, FOLDERID_Programs, FOLDERID_Startup,
        FOLDERID_Public, FOLDERID_PublicDesktop, FOLDERID_PublicDocuments, FOLDERID_PublicDownloads,
        FOLDERID_PublicPictures, FOLDERID_PublicMusic, FOLDERID_PublicVideos,
        FOLDERID_CommonStartMenu, FOLDERID_CommonPrograms, FOLDERID_CommonStartup,
        FOLDERID_ProgramData, FOLDERID_ProgramFiles, FOLDERID_ProgramFilesX86, FOLDERID_Windows };
    for (const auto& id : protectedFolders) {
        std::wstring protectedPath = Known(id);
        if (!protectedPath.empty() && Contains(path, protectedPath)) return false;
    }
    for (const auto& id : { FOLDERID_Windows, FOLDERID_ProgramFiles, FOLDERID_ProgramFilesX86 }) {
        std::wstring systemPath = Known(id);
        if (!systemPath.empty() && Contains(systemPath, path)) return false;
    }
    DWORD size = GetTempPathW(0, nullptr);
    if (size) {
        std::vector<wchar_t> temporary(size);
        DWORD length = GetTempPathW(size, temporary.data());
        if (length && length < size) {
            std::wstring temporaryPath = Normalize(temporary.data());
            if (!temporaryPath.empty() && Contains(path, temporaryPath)) return false;
        }
    }
    return true;
}

bool Owned(const std::wstring& path) {
    std::wstring marker = path + L"\\" + MarkerName;
    DWORD attributes = GetFileAttributesW(marker.c_str());
    if (attributes == INVALID_FILE_ATTRIBUTES || (attributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT))) return false;
    HANDLE file = CreateFileW(marker.c_str(), GENERIC_READ, FILE_SHARE_READ, nullptr, OPEN_EXISTING, FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    char buffer[128]{};
    DWORD read = 0;
    bool valid = ReadFile(file, buffer, sizeof(buffer), &read, nullptr) &&
        std::string(buffer, read) == MarkerText;
    CloseHandle(file);
    return valid;
}

bool EmptyDirectory(const std::wstring& path, const wchar_t* ignoredName = nullptr) {
    WIN32_FIND_DATAW data{};
    HANDLE find = FindFirstFileW((path + L"\\*").c_str(), &data);
    if (find == INVALID_HANDLE_VALUE) return GetLastError() == ERROR_FILE_NOT_FOUND;
    bool empty = true;
    do {
        if (wcscmp(data.cFileName, L".") && wcscmp(data.cFileName, L"..") &&
            (!ignoredName || wcscmp(data.cFileName, ignoredName))) { empty = false; break; }
    } while (FindNextFileW(find, &data));
    if (empty && GetLastError() != ERROR_NO_MORE_FILES) empty = false;
    FindClose(find);
    return empty;
}

DWORD WriteOwnershipMarker(const std::wstring& path) {
    int creation = SHCreateDirectoryExW(nullptr, path.c_str(), nullptr);
    if (creation != ERROR_SUCCESS && creation != ERROR_ALREADY_EXISTS && creation != ERROR_FILE_EXISTS)
        return static_cast<DWORD>(creation);
    std::wstring marker = path + L"\\" + MarkerName;
    HANDLE file = CreateFileW(marker.c_str(), GENERIC_WRITE, 0, nullptr, CREATE_NEW, FILE_ATTRIBUTE_HIDDEN | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (file == INVALID_HANDLE_VALUE) {
        DWORD error = GetLastError();
        return Owned(path) ? ERROR_SUCCESS : error;
    }
    DWORD written = 0;
    DWORD length = static_cast<DWORD>(strlen(MarkerText));
    BOOL success = WriteFile(file, MarkerText, length, &written, nullptr);
    DWORD error = !success ? GetLastError() : written == length ? ERROR_SUCCESS : ERROR_WRITE_FAULT;
    CloseHandle(file);
    if (error != ERROR_SUCCESS) DeleteFileW(marker.c_str());
    return error;
}

struct DataDirectoryProbe {
    std::vector<std::wstring> created;
    HANDLE file = INVALID_HANDLE_VALUE;
    ~DataDirectoryProbe() {
        if (file != INVALID_HANDLE_VALUE) CloseHandle(file);
        for (auto directory = created.rbegin(); directory != created.rend(); ++directory)
            RemoveDirectoryW(directory->c_str());
    }
};

DWORD ProbeDataDirectoryWriteAccess(const std::wstring& path) {
    if (HasRedirectedAncestor(path)) return ERROR_ACCESS_DENIED;
    DataDirectoryProbe probe;
    std::vector<std::wstring> missing;
    std::wstring parent = path;
    while (true) {
        DWORD attributes = GetFileAttributesW(parent.c_str());
        if (attributes != INVALID_FILE_ATTRIBUTES) {
            if (!(attributes & FILE_ATTRIBUTE_DIRECTORY)) return ERROR_DIRECTORY;
            break;
        }
        DWORD error = GetLastError();
        if (error != ERROR_FILE_NOT_FOUND && error != ERROR_PATH_NOT_FOUND) return error;
        if (parent.size() <= 3) return ERROR_PATH_NOT_FOUND;
        missing.push_back(parent);
        size_t separator = parent.find_last_of(L'\\');
        if (separator == std::wstring::npos) return ERROR_INVALID_NAME;
        parent.resize(separator == 2 ? 3 : separator);
    }
    for (auto directory = missing.rbegin(); directory != missing.rend(); ++directory) {
        if (CreateDirectoryW(directory->c_str(), nullptr)) probe.created.push_back(*directory);
        else {
            DWORD error = GetLastError();
            if (error != ERROR_ALREADY_EXISTS) return error;
            DWORD attributes = GetFileAttributesW(directory->c_str());
            if (attributes == INVALID_FILE_ATTRIBUTES) return GetLastError();
            if (!(attributes & FILE_ATTRIBUTE_DIRECTORY)) return ERROR_DIRECTORY;
        }
    }
    if (HasRedirectedAncestor(path)) return ERROR_ACCESS_DENIED;
    GUID id{};
    if (FAILED(CoCreateGuid(&id))) return ERROR_GEN_FAILURE;
    wchar_t unique[40]{};
    if (!StringFromGUID2(id, unique, 40)) return ERROR_GEN_FAILURE;
    std::wstring temporary = path + L"\\.audiopilot-write-probe-" + unique;
    probe.file = CreateFileW(temporary.c_str(), GENERIC_WRITE | DELETE, 0, nullptr, CREATE_NEW,
        FILE_ATTRIBUTE_TEMPORARY | FILE_FLAG_DELETE_ON_CLOSE | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (probe.file == INVALID_HANDLE_VALUE) return GetLastError();
    DWORD written = 0;
    if (!WriteFile(probe.file, "1", 1, &written, nullptr)) return GetLastError();
    return written == 1 ? ERROR_SUCCESS : ERROR_WRITE_FAULT;
}

bool RedirectedTree(const std::wstring& root) {
    std::vector<std::wstring> pending{ root };
    size_t entries = 0;
    while (!pending.empty()) {
        std::wstring path = pending.back();
        pending.pop_back();
        WIN32_FIND_DATAW data{};
        HANDLE find = FindFirstFileW((path + L"\\*").c_str(), &data);
        if (find == INVALID_HANDLE_VALUE) return true;
        bool unsafe = false;
        do {
            if (!wcscmp(data.cFileName, L".") || !wcscmp(data.cFileName, L"..")) continue;
            if (++entries > 100000 || (data.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT)) { unsafe = true; break; }
            if (data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) pending.push_back(path + L"\\" + data.cFileName);
        } while (FindNextFileW(find, &data));
        if (GetLastError() != ERROR_NO_MORE_FILES && !unsafe) unsafe = true;
        FindClose(find);
        if (unsafe) return true;
    }
    return false;
}

bool DeleteFileAllowReadOnly(const std::wstring& path) {
    if (DeleteFileW(path.c_str())) return true;
    DWORD error = GetLastError();
    if (error != ERROR_ACCESS_DENIED) return false;
    DWORD attributes = GetFileAttributesW(path.c_str());
    if (attributes == INVALID_FILE_ATTRIBUTES ||
        (attributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) ||
        !(attributes & FILE_ATTRIBUTE_READONLY)) {
        SetLastError(error);
        return false;
    }
    if (!SetFileAttributesW(path.c_str(), attributes & ~FILE_ATTRIBUTE_READONLY)) return false;
    return DeleteFileW(path.c_str()) != FALSE;
}

// SettingsService.DeleteSettingsFiles snapshots each known file before a reset.
// An interrupted reset can leave exactly one .reset-{32 hex digits}.tmp suffix.
std::wstring ResetSnapshotSource(const std::wstring& name) {
    const size_t suffix = 7 + 32 + 4;
    if (name.size() <= suffix) return {};
    const size_t start = name.size() - suffix;
    if (!Equal(name.substr(start, 7), L".reset-") || !Equal(name.substr(name.size() - 4), L".tmp") ||
        name.find_first_not_of(L"0123456789abcdefABCDEF", start + 7) != name.size() - 4) return {};
    return name.substr(0, start);
}

bool LocalStateFileName(const std::wstring& name, bool backup) {
    if (backup) {
        const std::wstring prefix = L"AudioPilot.log.bak";
        if (Equal(name, prefix)) return true;
        if (name.size() > prefix.size() + 1 && Equal(name.substr(0, prefix.size() + 1), prefix + L".")) {
            return name.find_first_not_of(L"0123456789", prefix.size() + 1) == std::wstring::npos;
        }
        const std::wstring rotatingPrefix = L"AudioPilot.log.rotating.";
        if (name.size() == rotatingPrefix.size() + 36 &&
            Equal(name.substr(0, rotatingPrefix.size()), rotatingPrefix) &&
            Equal(name.substr(name.size() - 4), L".tmp")) {
            return name.find_first_not_of(L"0123456789abcdefABCDEF", rotatingPrefix.size()) == name.size() - 4;
        }
        return false;
    }
    if (Equal(name, L"AudioPilot.log") || Equal(ResetSnapshotSource(name), L"DEVICES.txt")) return true;
    for (const std::wstring file : { L"window-placement.json", L"quick-panel-layouts.json", L"update-notification.json", L"update-check.json", L"mic-hold-recovery.json", L"DEVICES.txt" }) {
        if (Equal(name, file)) return true;
        if (name.size() != file.size() + 37 || !Equal(name.substr(0, file.size() + 1), file + L".") ||
            !Equal(name.substr(name.size() - 4), L".tmp")) continue;
        if (name.find_first_not_of(L"0123456789abcdefABCDEF", file.size() + 1) == name.size() - 4) return true;
    }
    return false;
}

bool SettingsStateFileName(const std::wstring& file, bool backup) {
    const std::wstring resetSource = ResetSnapshotSource(file);
    const std::wstring& name = resetSource.empty() ? file : resetSource;
    if (backup) {
        const std::wstring prefix = L"settings.json.bak.";
        if (Equal(name, L"settings.json.bak") || Equal(name, prefix + L"pending")) return true;
        return name.size() > prefix.size() && Equal(name.substr(0, prefix.size()), prefix) &&
            name.find_first_not_of(L"0123456789", prefix.size()) == std::wstring::npos;
    }
    if (Equal(name, L"settings.json")) return true;
    if (resetSource.empty() && (Equal(name, L"window-placement.json") || Equal(name, L"quick-panel-layouts.json"))) return true;
    const std::wstring prefix = L"settings.json.";
    if (name.size() == prefix.size() + 25 && Equal(name.substr(0, prefix.size()), prefix) &&
        Equal(name.substr(name.size() - 9), L".location") &&
        name.find_first_not_of(L"0123456789abcdefABCDEF", prefix.size()) == name.size() - 9) return true;
    return resetSource.empty() && name.size() == prefix.size() + 36 && Equal(name.substr(0, prefix.size()), prefix) &&
        Equal(name.substr(name.size() - 4), L".tmp") &&
        name.find_first_not_of(L"0123456789abcdefABCDEF", prefix.size()) == name.size() - 4;
}

DWORD CleanupLocalStateFiles(const std::wstring& path, bool backup = false, bool settings = false) {
    if (Normalize(path).empty() || HasRedirectedAncestor(path)) return ERROR_ACCESS_DENIED;
    HANDLE directory = CreateFileW(path.c_str(), FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE,
        nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr);
    if (directory == INVALID_HANDLE_VALUE) {
        DWORD error = GetLastError();
        return error == ERROR_FILE_NOT_FOUND || error == ERROR_PATH_NOT_FOUND ? ERROR_SUCCESS : error;
    }
    BY_HANDLE_FILE_INFORMATION info{};
    if (!GetFileInformationByHandle(directory, &info) || !(info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) ||
        (info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) || (!backup && !Owned(path))) {
        CloseHandle(directory);
        return ERROR_ACCESS_DENIED;
    }
    DWORD result = ERROR_SUCCESS;
    WIN32_FIND_DATAW data{};
    HANDLE find = FindFirstFileW((path + L"\\*").c_str(), &data);
    if (find != INVALID_HANDLE_VALUE) {
        do {
            if (settings ? !SettingsStateFileName(data.cFileName, backup) : !LocalStateFileName(data.cFileName, backup)) continue;
            if (data.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) { result = ERROR_ACCESS_DENIED; continue; }
            if (!DeleteFileAllowReadOnly(path + L"\\" + data.cFileName)) result = GetLastError();
        } while (FindNextFileW(find, &data));
        DWORD error = GetLastError();
        if (error != ERROR_NO_MORE_FILES) result = error;
        FindClose(find);
    } else {
        DWORD error = GetLastError();
        if (error != ERROR_FILE_NOT_FOUND) result = error;
    }
    if (!backup) {
        DWORD error = CleanupLocalStateFiles(path + L"\\backups", true, settings);
        if (error != ERROR_SUCCESS) result = error;
    }
    CloseHandle(directory);
    if (result == ERROR_SUCCESS && !backup && EmptyDirectory(path, MarkerName))
        if (!DeleteFileAllowReadOnly(path + L"\\" + MarkerName)) result = GetLastError();
    if (result == ERROR_SUCCESS && !RemoveDirectoryW(path.c_str())) {
        DWORD error = GetLastError();
        if (error != ERROR_DIR_NOT_EMPTY && error != ERROR_FILE_NOT_FOUND && error != ERROR_PATH_NOT_FOUND) result = error;
    }
    return result;
}

std::wstring RegistryString(const wchar_t* key, const wchar_t* name) {
    DWORD bytes = 0;
    if (RegGetValueW(HKEY_CURRENT_USER, key, name, RRF_RT_REG_SZ | RRF_RT_REG_EXPAND_SZ | RRF_SUBKEY_WOW6464KEY, nullptr, nullptr, &bytes) != ERROR_SUCCESS) return {};
    std::vector<wchar_t> value(static_cast<size_t>(bytes) / sizeof(wchar_t) + 1);
    if (RegGetValueW(HKEY_CURRENT_USER, key, name, RRF_RT_REG_SZ | RRF_RT_REG_EXPAND_SZ | RRF_SUBKEY_WOW6464KEY, nullptr, value.data(), &bytes) != ERROR_SUCCESS) return {};
    return value.data();
}

// Browser registration is a runtime opt-in. Only remove the pair pointing
// at this installation, and preserve other values and subkeys.
void RemoveOwnedBrowserHosts(const std::wstring& executable) {
    const auto directory = executable.substr(0, executable.find_last_of(L'\\') + 1);
    for (const auto vendor : { L"Microsoft\\Edge", L"Google\\Chrome", L"Mozilla" }) {
        const auto path = std::wstring(L"Software\\") + vendor + L"\\NativeMessagingHosts\\com.audiopilot.browser";
        const auto file = directory + (Equal(vendor, L"Mozilla") ? L"audiopilot.gecko.json" : L"audiopilot.chromium.json");
        // Read and delete on the same key handle. Only literal REG_SZ paths
        // written by AudioPilot qualify, never another owner's expandable paths.
        std::vector<wchar_t> buffer((std::max)(file.size(), executable.size()) + 1);
        HKEY key = nullptr;
        if (RegOpenKeyExW(HKEY_CURRENT_USER, path.c_str(), 0, KEY_QUERY_VALUE | KEY_SET_VALUE | KEY_WOW64_64KEY, &key) != ERROR_SUCCESS) continue;
        auto matches = [&](const wchar_t* name, const std::wstring& expected, bool allowMissing) {
            DWORD bytes = static_cast<DWORD>(buffer.size() * sizeof(wchar_t));
            const auto status = RegGetValueW(key, nullptr, name, RRF_RT_REG_SZ | RRF_NOEXPAND, nullptr, buffer.data(), &bytes);
            return (allowMissing && status == ERROR_FILE_NOT_FOUND) ||
                (status == ERROR_SUCCESS && bytes == (expected.size() + 1) * sizeof(wchar_t) &&
                 CompareStringOrdinal(buffer.data(), -1, expected.c_str(), -1, TRUE) == CSTR_EQUAL);
        };
        DWORD children = 0, values = 0;
        const bool owned = matches(L"AudioPilotApplication", executable, false) && matches(L"", file, true);
        const auto removed = owned ? RegDeleteValueW(key, L"") : ERROR_ACCESS_DENIED;
        const bool empty = (removed == ERROR_SUCCESS || removed == ERROR_FILE_NOT_FOUND) &&
            RegDeleteValueW(key, L"AudioPilotApplication") == ERROR_SUCCESS &&
            RegQueryInfoKeyW(key, nullptr, nullptr, nullptr, &children, nullptr, nullptr, &values, nullptr, nullptr, nullptr, nullptr) == ERROR_SUCCESS &&
            !children && !values;
        RegCloseKey(key);
        if (empty) RegDeleteKeyExW(HKEY_CURRENT_USER, path.c_str(), KEY_WOW64_64KEY, 0);
    }
}

bool OwnedCommand(const std::wstring& command, const std::wstring& executable) {
    if (command.empty()) return false;
    if (Equal(Normalize(command), executable)) return true;
    int count = 0;
    LPWSTR* args = CommandLineToArgvW(command.c_str(), &count);
    bool owned = args && count > 0 && Equal(Normalize(args[0]), executable);
    if (args) LocalFree(args);
    return owned;
}

bool OwnedTask(IRegisteredTask* task, const std::wstring& executable) {
    ComPtr<ITaskDefinition> definition;
    ComPtr<IActionCollection> actions;
    ComPtr<IAction> action;
    ComPtr<IExecAction> exec;
    LONG count = 0;
    if (FAILED(task->get_Definition(&definition)) || FAILED(definition->get_Actions(&actions)) ||
        FAILED(actions->get_Count(&count)) || count != 1 || FAILED(actions->get_Item(1, &action)) ||
        FAILED(action.As(&exec))) return false;
    BSTR path = nullptr;
    if (FAILED(exec->get_Path(&path))) return false;
    bool owned = path && Equal(Normalize(path), executable);
    SysFreeString(path);
    return owned;
}

#include "UpdaterCleanup.h"

void CleanupTemporaryDiagnosticDirectory(const std::wstring& path) {
    if (Normalize(path).empty() || HasRedirectedAncestor(path)) return;
    std::vector<std::wstring> files;
    bool hasBackups = false;
    bool safe = true;
    {
        UpdateHandle directory(CreateFileW(path.c_str(), FILE_LIST_DIRECTORY | FILE_READ_ATTRIBUTES, FILE_SHARE_READ | FILE_SHARE_WRITE,
            nullptr, OPEN_EXISTING, FILE_FLAG_BACKUP_SEMANTICS | FILE_FLAG_OPEN_REPARSE_POINT, nullptr));
        BY_HANDLE_FILE_INFORMATION info{};
        if (!directory.Valid() || !GetFileInformationByHandle(directory.value, &info) ||
            !(info.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) || (info.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT)) return;
        WIN32_FIND_DATAW data{};
        HANDLE find = FindFirstFileW((path + L"\\*").c_str(), &data);
        if (find == INVALID_HANDLE_VALUE) return;
        do {
            if (!wcscmp(data.cFileName, L".") || !wcscmp(data.cFileName, L"..")) continue;
            if (data.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) { safe = false; break; }
            std::wstring entryPath = path + L"\\" + data.cFileName;
            if ((data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) && Equal(data.cFileName, L"backups")) {
                hasBackups = true;
                WIN32_FIND_DATAW backupData{};
                HANDLE backupFind = FindFirstFileW((entryPath + L"\\*").c_str(), &backupData);
                if (backupFind != INVALID_HANDLE_VALUE) {
                    do {
                        if (!wcscmp(backupData.cFileName, L".") || !wcscmp(backupData.cFileName, L"..")) continue;
                        if ((backupData.dwFileAttributes & (FILE_ATTRIBUTE_DIRECTORY | FILE_ATTRIBUTE_REPARSE_POINT)) ||
                            !LocalStateFileName(backupData.cFileName, true)) { safe = false; break; }
                        files.push_back(entryPath + L"\\" + backupData.cFileName);
                    } while (FindNextFileW(backupFind, &backupData));
                    if (safe && GetLastError() != ERROR_NO_MORE_FILES) safe = false;
                    FindClose(backupFind);
                } else if (GetLastError() != ERROR_FILE_NOT_FOUND) {
                    safe = false;
                }
                if (!safe) break;
            } else if (!(data.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) && Equal(data.cFileName, L"AudioPilot.log")) {
                files.push_back(entryPath);
            } else {
                safe = false;
                break;
            }
        } while (FindNextFileW(find, &data));
        if (safe && GetLastError() != ERROR_NO_MORE_FILES) safe = false;
        FindClose(find);
    }
    if (!safe) return;
    for (const auto& file : files) {
        if (!DeleteFileAllowReadOnly(file)) return;
    }
    if (hasBackups) RemoveDirectoryW((path + L"\\backups").c_str());
    RemoveDirectoryW(path.c_str());
}

void CleanupTemporaryDiagnostics(const std::wstring& tempRoot) {
    std::wstring normalized = Normalize(tempRoot);
    if (normalized.empty()) return;
    std::wstring diagnosticsRoot = normalized + L"\\AudioPilot.Diagnostics";
    if (HasRedirectedAncestor(diagnosticsRoot)) return;
    WIN32_FIND_DATAW entry{};
    HANDLE find = FindFirstFileW((diagnosticsRoot + L"\\*").c_str(), &entry);
    if (find != INVALID_HANDLE_VALUE) {
        do {
            if (!(entry.dwFileAttributes & FILE_ATTRIBUTE_DIRECTORY) ||
                (entry.dwFileAttributes & FILE_ATTRIBUTE_REPARSE_POINT) ||
                !UpdateGuidName(entry.cFileName)) continue;
            CleanupTemporaryDiagnosticDirectory(diagnosticsRoot + L"\\" + entry.cFileName);
        } while (FindNextFileW(find, &entry));
        FindClose(find);
    }
    RemoveDirectoryW(diagnosticsRoot.c_str());
}

void RemoveEmptyRegistryKey(const wchar_t* path) {
    HKEY key = nullptr;
    if (RegOpenKeyExW(HKEY_CURRENT_USER, path, 0, KEY_QUERY_VALUE, &key) != ERROR_SUCCESS) return;
    DWORD children = 0, values = 0;
    const auto status = RegQueryInfoKeyW(key, nullptr, nullptr, nullptr, &children, nullptr, nullptr,
        &values, nullptr, nullptr, nullptr, nullptr);
    // RegDeleteKey alone would also delete unrelated values in a key with no children.
    if (status == ERROR_SUCCESS && children == 0 && values == 0) RegDeleteKeyW(HKEY_CURRENT_USER, path);
    RegCloseKey(key);
}

void CleanupShellAndRegistryTraces() {
    // MSI removes the individual registry values. Only prune empty product and publisher containers.
    RemoveEmptyRegistryKey(RegistryPath);
    RemoveEmptyRegistryKey(L"Software\\Haanuwaa");
    HRESULT initialized = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
    {
        ComPtr<ICustomDestinationList> destinations;
        if (SUCCEEDED(CoCreateInstance(CLSID_DestinationList, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&destinations)))) {
            destinations->DeleteList(L"Haanuwaa.AudioPilot");
        }
    }
    if (SUCCEEDED(initialized)) CoUninitialize();
}
}

extern "C" __declspec(dllexport) UINT __stdcall ValidateDataFolder(MSIHANDLE session) noexcept {
    try {
        bool removing = Property(session, L"REMOVE") == L"ALL";
        MsiSetPropertyW(session, L"AudioPilotVerifiedCleanupRoot", L"");
        if (removing && (Property(session, L"AUDIOPILOT_CLEAN_UNINSTALL") != L"1" || !Property(session, L"UPGRADINGPRODUCTCODE").empty())) return ERROR_SUCCESS;
        std::wstring path = Normalize(removing ? RegistryString(RegistryPath, L"DataFolder") : Property(session, L"AUDIOPILOT_DATA_FOLDER"));
        std::wstring installProperty = Property(session, L"INSTALLFOLDER");
        std::wstring install = installProperty.empty() ? Known(FOLDERID_LocalAppData) + L"\\AudioPilot" : Normalize(installProperty);
        if (install.empty()) throw std::runtime_error("Unsafe installation path");
        if (!SafeDataPath(path, install)) throw std::runtime_error("Unsafe data path");
        DWORD attributes = GetFileAttributesW(path.c_str());
        bool exists = attributes != INVALID_FILE_ATTRIBUTES;
        if (exists && !(attributes & FILE_ATTRIBUTE_DIRECTORY)) throw std::runtime_error("Data path is not a directory");
        if (removing) {
            if (exists && (!Owned(path) || RedirectedTree(path))) throw std::runtime_error("Data directory ownership or redirection check failed");
            MsiSetPropertyW(session, L"AudioPilotVerifiedCleanupRoot", exists ? path.c_str() : L"");
        } else {
            bool defaultFolder = Equal(path, Known(FOLDERID_RoamingAppData) + L"\\AudioPilot");
            if (exists && !Owned(path) && !EmptyDirectory(path) && !defaultFolder) throw std::runtime_error("Custom data folder is not dedicated to AudioPilot");
            DWORD error = ProbeDataDirectoryWriteAccess(path);
            if (error != ERROR_SUCCESS) {
                Message(session, L"AudioPilot data folder write check failed; Windows error " + std::to_wstring(error) + L".");
                throw std::runtime_error("Data folder is not writable");
            }
        }
        return ERROR_SUCCESS;
    } catch (...) {
        ReportInvalidDataFolder(session);
        return ERROR_INSTALL_FAILURE;
    }
}

extern "C" __declspec(dllexport) UINT __stdcall RecordDataFolderOwnership(MSIHANDLE session) noexcept {
    auto fail = [&](DWORD error) {
        Message(session, L"AudioPilot could not record data folder ownership; Windows error " + std::to_wstring(error) +
            L". Installation has completed, but clean uninstall may be unable to remove saved data. Normal uninstall preserves it.");
        return ERROR_INSTALL_FAILURE;
    };
    try {
        std::wstring path = Normalize(Property(session, L"AUDIOPILOT_DATA_FOLDER"));
        std::wstring install = Normalize(Property(session, L"INSTALLFOLDER"));
        if (!SafeDataPath(path, install)) return fail(ERROR_INVALID_NAME);
        DWORD error = WriteOwnershipMarker(path);
        if (error != ERROR_SUCCESS) return fail(error);
        std::wstring local = Known(FOLDERID_LocalAppData);
        if (local.empty()) return fail(ERROR_PATH_NOT_FOUND);
        local += L"\\AudioPilot";
        DWORD attributes = GetFileAttributesW(local.c_str());
        if (HasRedirectedAncestor(local) || (attributes != INVALID_FILE_ATTRIBUTES &&
            !Equal(local, install) && !Owned(local) && !EmptyDirectory(local))) {
            Message(session, L"AudioPilot local state ownership was not recorded because an unrelated or redirected folder already exists.");
        } else {
            error = WriteOwnershipMarker(local);
            if (error != ERROR_SUCCESS) return fail(error);
        }
        return ERROR_SUCCESS;
    } catch (...) { return fail(ERROR_GEN_FAILURE); }
}

extern "C" __declspec(dllexport) UINT __stdcall CleanupOwnedStartup(MSIHANDLE session) noexcept {
    try {
        std::wstring executable = Normalize(Property(session, L"INSTALLFOLDER") + L"\\AudioPilot.exe");
        if (executable.empty()) return ERROR_SUCCESS;
        RemoveOwnedBrowserHosts(executable);
        const wchar_t* runKey = L"Software\\Microsoft\\Windows\\CurrentVersion\\Run";
        if (OwnedCommand(RegistryString(runKey, L"AudioPilot"), executable)) {
            HKEY key = nullptr;
            bool deletedOwnedRun = false;
            if (RegOpenKeyExW(HKEY_CURRENT_USER, runKey, 0, KEY_QUERY_VALUE | KEY_SET_VALUE | KEY_WOW64_64KEY, &key) == ERROR_SUCCESS) {
                if (OwnedCommand(RegistryString(runKey, L"AudioPilot"), executable)) {
                    deletedOwnedRun = RegDeleteValueW(key, L"AudioPilot") == ERROR_SUCCESS;
                }
                RegCloseKey(key);
            }
            if (deletedOwnedRun) {
                HKEY approvedKey = nullptr;
                if (RegOpenKeyExW(HKEY_CURRENT_USER, L"Software\\Microsoft\\Windows\\CurrentVersion\\Explorer\\StartupApproved\\Run",
                    0, KEY_SET_VALUE | KEY_WOW64_64KEY, &approvedKey) == ERROR_SUCCESS) {
                    RegDeleteValueW(approvedKey, L"AudioPilot");
                    RegCloseKey(approvedKey);
                }
            }
        }
        HRESULT initialized = CoInitializeEx(nullptr, COINIT_APARTMENTTHREADED);
        {
            ComPtr<ITaskService> service;
            ComPtr<ITaskFolder> folder;
            ComPtr<IRegisteredTask> task;
            VARIANT empty{};
            std::wstring name = L"AudioPilot Startup " + Property(session, L"UserSID");
            BSTR root = SysAllocString(L"\\");
            BSTR taskName = SysAllocString(name.c_str());
            if (SUCCEEDED(CoCreateInstance(CLSID_TaskScheduler, nullptr, CLSCTX_INPROC_SERVER, IID_PPV_ARGS(&service))) &&
                SUCCEEDED(service->Connect(empty, empty, empty, empty)) && SUCCEEDED(service->GetFolder(root, &folder)) &&
                SUCCEEDED(folder->GetTask(taskName, &task)) && OwnedTask(task.Get(), executable)) {
                folder->DeleteTask(taskName, 0);
            }
            SysFreeString(root);
            SysFreeString(taskName);
        }
        if (SUCCEEDED(initialized)) CoUninitialize();
        CleanupShellAndRegistryTraces();
        Message(session, L"AudioPilot startup cleanup checked executable ownership; unrelated registrations were preserved.");
    } catch (...) { Message(session, L"AudioPilot startup cleanup could not complete; unrelated registrations were preserved."); }
    return ERROR_SUCCESS;
}

extern "C" __declspec(dllexport) UINT __stdcall CleanupLocalState(MSIHANDLE session) noexcept {
    try {
        if (Property(session, L"REMOVE") != L"ALL" || Property(session, L"AUDIOPILOT_CLEAN_UNINSTALL") != L"1" ||
            !Property(session, L"UPGRADINGPRODUCTCODE").empty()) return ERROR_SUCCESS;
        std::wstring local = Known(FOLDERID_LocalAppData);
        std::wstring executable = Normalize(Property(session, L"INSTALLFOLDER") + L"\\AudioPilot.exe");
        if (!local.empty() && !executable.empty()) CleanupUpdaterState(local + L"\\AudioPilot", executable);
        DWORD error = local.empty() ? ERROR_PATH_NOT_FOUND : CleanupLocalStateFiles(local + L"\\AudioPilot");
        // Only the validated, private property survives removal of the MSI registry component.
        // Recheck ownership after commit and never recursively remove the user's directory.
        std::wstring settings = Normalize(Property(session, L"AudioPilotVerifiedCleanupRoot"));
        if (!settings.empty()) {
            std::wstring install = Normalize(Property(session, L"INSTALLFOLDER"));
            DWORD settingsError = !install.empty() && SafeDataPath(settings, install) && Owned(settings) && !RedirectedTree(settings)
                ? CleanupLocalStateFiles(settings, false, true) : ERROR_ACCESS_DENIED;
            if (settingsError != ERROR_SUCCESS) error = settingsError;
        }
        DWORD tempSize = GetTempPathW(0, nullptr);
        if (tempSize > 0) {
            std::vector<wchar_t> tempBuffer(tempSize);
            DWORD tempLength = GetTempPathW(tempSize, tempBuffer.data());
            if (tempLength > 0 && tempLength < tempSize) CleanupTemporaryDiagnostics(tempBuffer.data());
        }
        CleanupShellAndRegistryTraces();
        Message(session, L"AudioPilot local state cleanup completed; Windows error " + std::to_wstring(error) + L". Unknown files were preserved.");
    } catch (...) { Message(session, L"AudioPilot local state cleanup could not complete; unknown files were preserved."); }
    return ERROR_SUCCESS;
}
