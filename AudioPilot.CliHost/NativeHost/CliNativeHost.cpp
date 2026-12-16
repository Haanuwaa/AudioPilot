#ifndef WIN32_LEAN_AND_MEAN
#define WIN32_LEAN_AND_MEAN
#endif
#ifndef NOMINMAX
#define NOMINMAX
#endif

#include <windows.h>

#define NETHOST_USE_AS_STATIC
#include <nethost.h>
#include <hostfxr.h>

#include <string>
#include <vector>

#include "../../AudioPilot.Updater/PortableLauncher/CliPipeForwarder.hpp"

namespace {

std::wstring GetCurrentExecutablePath() {
    std::wstring buffer(MAX_PATH, L'\0');
    for (;;) {
        DWORD len = GetModuleFileNameW(nullptr, buffer.data(), static_cast<DWORD>(buffer.size()));
        if (len == 0) return {};
        if (len < buffer.size() - 1) {
            buffer.resize(len);
            return buffer;
        }
        if (buffer.size() >= 32768) return {};
        buffer.resize(buffer.size() * 2);
    }
}

std::wstring ParentDirOf(const std::wstring& path) {
    size_t pos = path.find_last_of(L"\\/");
    return pos == std::wstring::npos ? std::wstring{} : path.substr(0, pos);
}

bool FileExists(const std::wstring& path) {
    DWORD attrs = GetFileAttributesW(path.c_str());
    return attrs != INVALID_FILE_ATTRIBUTES && (attrs & FILE_ATTRIBUTE_DIRECTORY) == 0;
}

void HOSTFXR_CALLTYPE SuppressRuntimeDiagnostic(const char_t*) {}

int RunManagedCliHost(const std::wstring& exePath, const std::vector<std::wstring>& args) {
    std::wstring exeDir = ParentDirOf(exePath);
    if (exeDir.empty()) {
        audiopilot::cli_forward::WriteCliError(
            audiopilot::cli_forward::WantsJson(args),
            7,
            "cli-host-unavailable",
            "AudioPilot CLI could not resolve its installation directory.");
        return 7;
    }

    std::wstring dllPath = exeDir + L"\\AudioPilot.Cli.dll";
    if (!FileExists(dllPath)) {
        audiopilot::cli_forward::WriteCliError(
            audiopilot::cli_forward::WantsJson(args),
            7,
            "cli-host-unavailable",
            "AudioPilot.Cli.dll was not found beside AudioPilot.Cli.exe.");
        return 7;
    }

    std::wstring localHostfxr = exeDir + L"\\hostfxr.dll";
    bool isSelfContained = FileExists(localHostfxr);
    std::wstring hostfxrPath;
    if (isSelfContained) {
        hostfxrPath = localHostfxr;
    } else {
        get_hostfxr_parameters params{};
        params.size = sizeof(get_hostfxr_parameters);
        params.assembly_path = dllPath.c_str();
        size_t bufferSize = 0;
        (void)get_hostfxr_path(nullptr, &bufferSize, &params);
        if (bufferSize == 0) {
            audiopilot::cli_forward::WriteCliError(
                audiopilot::cli_forward::WantsJson(args),
                7,
                "dotnet-runtime-missing",
                "Could not locate the .NET runtime (hostfxr.dll) required to run AudioPilot CLI.");
            return 7;
        }
        hostfxrPath.resize(bufferSize);
        if (get_hostfxr_path(hostfxrPath.data(), &bufferSize, &params) != 0) {
            audiopilot::cli_forward::WriteCliError(
                audiopilot::cli_forward::WantsJson(args),
                7,
                "dotnet-runtime-missing",
                "Could not locate the .NET runtime (hostfxr.dll) required to run AudioPilot CLI.");
            return 7;
        }
        size_t nulPos = hostfxrPath.find(L'\0');
        if (nulPos != std::wstring::npos) {
            hostfxrPath.resize(nulPos);
        }
    }

    HMODULE hostfxrModule = LoadLibraryExW(hostfxrPath.c_str(), nullptr, LOAD_WITH_ALTERED_SEARCH_PATH);
    if (!hostfxrModule) {
        audiopilot::cli_forward::WriteCliError(
            audiopilot::cli_forward::WantsJson(args),
            7,
            "dotnet-runtime-load-failed",
            "Failed to load hostfxr.dll for AudioPilot CLI.");
        return 7;
    }

    auto initFn = reinterpret_cast<hostfxr_initialize_for_dotnet_command_line_fn>(
        GetProcAddress(hostfxrModule, "hostfxr_initialize_for_dotnet_command_line"));
    auto runFn = reinterpret_cast<hostfxr_run_app_fn>(
        GetProcAddress(hostfxrModule, "hostfxr_run_app"));
    auto closeFn = reinterpret_cast<hostfxr_close_fn>(
        GetProcAddress(hostfxrModule, "hostfxr_close"));
    if (!initFn || !runFn || !closeFn) {
        FreeLibrary(hostfxrModule);
        audiopilot::cli_forward::WriteCliError(
            audiopilot::cli_forward::WantsJson(args),
            7,
            "dotnet-runtime-load-failed",
            "Loaded hostfxr.dll is missing required entry points.");
        return 7;
    }

    std::vector<const wchar_t*> managedArgv;
    managedArgv.reserve(args.size() + 1);
    managedArgv.push_back(dllPath.c_str());
    for (const auto& arg : args) {
        managedArgv.push_back(arg.c_str());
    }

    hostfxr_initialize_parameters initParams{};
    initParams.size = sizeof(hostfxr_initialize_parameters);
    initParams.host_path = exePath.c_str();
    initParams.dotnet_root = isSelfContained ? exeDir.c_str() : nullptr;

    // Runtime initialization errors can include absolute paths even before managed redaction starts.
    // Keep the detailed runtime diagnostics for ordinary interactive use.
    const bool wantsJson = audiopilot::cli_forward::WantsJson(args);
    const bool redact = std::any_of(args.begin(), args.end(), [](const auto& arg) {
        return audiopilot::cli_forward::EqualsIgnoreCaseAscii(audiopilot::cli_forward::TrimAsciiWhitespace(arg), L"--redact");
    });
    auto setWriter = (wantsJson || redact) ? reinterpret_cast<hostfxr_set_error_writer_fn>(
        GetProcAddress(hostfxrModule, "hostfxr_set_error_writer")) : nullptr;
    auto previousWriter = setWriter ? setWriter(SuppressRuntimeDiagnostic) : nullptr;

    hostfxr_handle handle = nullptr;
    int32_t initRc = initFn(
        static_cast<int>(managedArgv.size()),
        managedArgv.data(),
        &initParams,
        &handle);
    if (initRc < 0 || handle == nullptr) {
        if (handle != nullptr) closeFn(handle);
        if (setWriter) setWriter(previousWriter);
        FreeLibrary(hostfxrModule);
        audiopilot::cli_forward::WriteCliError(
            wantsJson, 7, "dotnet-runtime-load-failed",
            "AudioPilot CLI could not initialize .NET. Check the installed runtime and application files.");
        return 7;
    }

    int32_t runRc = runFn(handle);
    closeFn(handle);
    if (setWriter) setWriter(previousWriter);
    FreeLibrary(hostfxrModule);
    return static_cast<int>(runRc);
}

bool ConsumeSkipNativeForwardEnv() {
    wchar_t buffer[8]{};
    DWORD len = GetEnvironmentVariableW(L"AUDIOPILOT_CLI_SKIP_NATIVE_FORWARD", buffer, static_cast<DWORD>(std::size(buffer)));
    if (len > 0 || GetLastError() != ERROR_ENVVAR_NOT_FOUND) {
        SetEnvironmentVariableW(L"AUDIOPILOT_CLI_SKIP_NATIVE_FORWARD", nullptr);
    }
    return len == 1 && buffer[0] == L'1';
}

}  // namespace

int wmain(int argc, wchar_t* argv[]) {
    std::vector<std::wstring> args;
    if (argc > 1) {
        args.reserve(static_cast<size_t>(argc - 1));
        for (int i = 1; i < argc; ++i) {
            args.emplace_back(argv[i]);
        }
    }

    if (!ConsumeSkipNativeForwardEnv()) {
        int fastExitCode = 0;
        if (audiopilot::cli_forward::TryForwardCliOverPipe(args, fastExitCode)) {
            return fastExitCode;
        }
    }

    std::wstring exePath = GetCurrentExecutablePath();
    return RunManagedCliHost(exePath, args);
}
