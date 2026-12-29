"""One-shot, read-only exploration of an installed Voicemeeter Remote API."""

import argparse
import ctypes as ct
import json
from pathlib import Path, PureWindowsPath
import stat
import sys
import sysconfig
import time


UNINSTALL = r"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VB:Voicemeeter {17359A74-1236-5467}"
LIBRARIES = {"win32": "VoicemeeterRemote.dll", "win-amd64": "VoicemeeterRemote64.dll"}
# Indexed by GetVoicemeeterType. Bus indexes follow hardware outputs, then virtual outputs.
LAYOUTS = {
    1: ("Standard", 3, ("A1", "B1")),
    2: ("Banana", 5, ("A1", "A2", "A3", "B1", "B2")),
    3: ("Potato", 8, ("A1", "A2", "A3", "A4", "A5", "B1", "B2", "B3")),
}


class Unavailable(Exception):
    """Only fixed diagnostic codes may appear here. Never include paths or labels."""


def registered_library(uninstall, roots, platform):
    if platform not in LIBRARIES:
        raise Unavailable("unsupported-process")
    # The vendor stores the uninstaller file path, not a DLL path. Never execute this value.
    path = PureWindowsPath(uninstall.removeprefix('"').removesuffix('"'))
    for root in roots:
        folder = PureWindowsPath(root) / "VB" / "Voicemeeter"
        if (folder.is_absolute() and len(folder.drive) == 2 and ".." not in folder.parts
                and path.parent == folder and path.suffix.lower() == ".exe"):
            return folder / LIBRARIES[platform]
    raise Unavailable("unsupported-install-location")


def discover():
    if sys.platform != "win32":
        raise Unavailable("windows-only")
    import winreg

    def value(key, name, view):
        try:
            with winreg.OpenKey(winreg.HKEY_LOCAL_MACHINE, key, 0, winreg.KEY_READ | view) as handle:
                text, kind = winreg.QueryValueEx(handle, name)
                if kind != winreg.REG_SZ or not text:
                    raise Unavailable("invalid-installation")
                return text
        except FileNotFoundError:
            return None

    views = (winreg.KEY_WOW64_64KEY, winreg.KEY_WOW64_32KEY)
    registrations = [text for view in views if (text := value(UNINSTALL, "UninstallString", view))]
    if not registrations:
        raise Unavailable("not-registered")
    roots = [value(r"SOFTWARE\Microsoft\Windows\CurrentVersion", "ProgramFilesDir", view) for view in views]
    paths = {registered_library(text, filter(None, roots), sysconfig.get_platform()) for text in registrations}
    if len(paths) != 1:
        raise Unavailable("conflicting-installations")
    path = Path(paths.pop())
    for part in [*reversed(path.parents), path]:
        if part.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
            raise Unavailable("unsupported-install-location")
    if not path.is_file():
        raise Unavailable("missing-library")
    return path


def bind(library):
    # Bind every export before login. Deliberately no setters, launcher or audio callback.
    for name, signature in {
        "VBVMR_Login": [],
        "VBVMR_Logout": [],
        "VBVMR_IsParametersDirty": [],
        "VBVMR_GetVoicemeeterType": [ct.POINTER(ct.c_int32)],
        "VBVMR_GetVoicemeeterVersion": [ct.POINTER(ct.c_int32)],
        "VBVMR_GetParameterFloat": [ct.c_char_p, ct.POINTER(ct.c_float)],
        "VBVMR_GetParameterStringW": [ct.c_char_p, ct.POINTER(ct.c_wchar)],
    }.items():
        function = getattr(library, name)
        function.argtypes = signature
        function.restype = ct.c_int32
    return library


def read_snapshot(api, labels, route=None):
    def read_number(getter):
        result = ct.c_int32()
        if getter(ct.byref(result)) != 0:
            raise Unavailable("identity-unavailable")
        return result.value

    def label(key):
        if not labels:
            return {}
        buf = ct.create_unicode_buffer(512)
        if api.VBVMR_GetParameterStringW(key.encode("ascii"), buf) or "\0" not in buf[:]:
            raise Unavailable("label-unavailable")
        return {"label": buf.value}

    def flag(key, error="control-unavailable"):
        result = ct.c_float(float("nan"))
        if api.VBVMR_GetParameterFloat(key.encode("ascii"), ct.byref(result)) or result.value not in (0, 1):
            raise Unavailable(error)
        return result.value == 1

    def assigned(strip, bus):
        return flag(f"Strip[{strip}].{bus}", "assignment-unavailable")

    edition = read_number(api.VBVMR_GetVoicemeeterType)
    if edition not in LAYOUTS:
        raise Unavailable("unknown-edition")
    name, count, buses = LAYOUTS[edition]
    version = read_number(api.VBVMR_GetVoicemeeterVersion)
    if version <= 0:
        raise Unavailable("identity-unavailable")
    identity = {"edition": name, "version": ".".join(str(version >> shift & 255) for shift in (24, 16, 8, 0))}
    if route is not None:
        number, bus = route
        if not 1 <= number <= count or bus not in buses:
            raise Unavailable("route-unavailable")
        i, j = number - 1, buses.index(bus)
        # Read only the requested send, its controls and the shared solo context.
        # Report button states, never infer audibility or privacy from these.
        solos = [s + 1 for s in range(count) if flag(f"Strip[{s}].Solo")]
        report = {
            "status": "route",
            **identity,
            "strip": {"number": number, "muted": flag(f"Strip[{i}].Mute"), **label(f"Strip[{i}].Label")},
            "bus": {
                "id": bus, "muted": flag(f"Bus[{j}].Mute"),
                "normal": flag(f"Bus[{j}].mode.normal"), "composite": flag(f"Bus[{j}].mode.Composite"),
                **label(f"Bus[{j}].Label"),
            },
            "assigned": assigned(i, bus),
            "soloStrips": solos,
        }
        report["checks"] = route_checks(report)
        return report
    return {
        "status": "snapshot",
        **identity,
        "buses": [{"bus": bus, **label(f"Bus[{i}].Label")} for i, bus in enumerate(buses)],
        "strips": [
            {"index": i, **label(f"Strip[{i}].Label"), "assigned": [bus for bus in buses if assigned(i, bus)]}
            for i in range(count)
        ],
    }


def route_checks(report):
    checks = []
    bus = report["bus"]
    if bus["composite"]:
        checks.append("check-composite-patch")
    elif not bus["normal"]:
        checks.append("check-bus-mode")
    if not report["assigned"]:
        checks.append("send-off")
    if report["strip"]["muted"]:
        checks.append("strip-muted")
    if bus["muted"]:
        checks.append("bus-muted")
    if report["soloStrips"] and report["strip"]["number"] not in report["soloStrips"]:
        checks.append("check-other-solos")
    return checks


def inspect(api, labels=False, route=None):
    def changed(initial=False):
        state = api.VBVMR_IsParametersDirty()
        if initial and state == -2:
            # Match the desktop's startup grace period. Never reconnect mid-snapshot.
            for _ in range(6):
                time.sleep(0.02)
                state = api.VBVMR_IsParametersDirty()
                if state != -2:
                    break
            if state == -2:
                raise Unavailable("server-unreachable")
        if state not in (0, 1):
            raise Unavailable("disconnected")
        return state == 1

    login = api.VBVMR_Login()
    if login < 0:
        raise Unavailable("login-failed")
    try:
        if login not in (0, 1):
            raise Unavailable("unknown-login-status")
        # One thread owns IsParametersDirty. Never print a half-read matrix after a change.
        previous = None
        for attempt in range(10):
            if attempt:
                time.sleep(0.02)
            dirty = changed(initial=previous is None)
            snapshot = read_snapshot(api, labels, route)
            if not dirty and snapshot == previous and not changed():
                return snapshot
            previous = snapshot
        raise Unavailable("unstable-snapshot")
    finally:
        if api.VBVMR_Logout() != 0:
            raise Unavailable("logout-failed")


def main():
    parser = argparse.ArgumentParser(description=__doc__, allow_abbrev=False)
    parser.add_argument("--inspect", action="store_true", help="read strip assignments from the running mixer")
    parser.add_argument("--labels", action="store_true", help="include potentially identifying strip and bus names")
    parser.add_argument("--route", nargs=2, metavar=("STRIP", "BUS"),
                        help="inspect one route, counting strips from 1, e.g. --route 4 B1")
    args = parser.parse_args()
    if (args.labels or args.route) and not args.inspect:
        parser.error("--labels and --route require --inspect")
    route = None
    if args.route:
        strip, bus = args.route
        if len(strip) != 1 or strip not in "12345678" or bus.upper() not in LAYOUTS[3][2]:
            parser.error("expected a strip number (1-8) and bus (A1-A5 or B1-B3)")
        route = int(strip), bus.upper()
    try:
        library = discover()
        result = {"status": "library-found"}
        if args.inspect:
            # LOAD_LIBRARY_SEARCH_SYSTEM32 restricts dependency lookup. Primary DLL path is absolute.
            result = inspect(bind(ct.WinDLL(str(library), winmode=0x800)), args.labels, route)
    except Unavailable as error:
        print(json.dumps({"status": str(error)}))
        return 1
    except (OSError, AttributeError, ValueError, ct.ArgumentError):
        print('{"status": "installation-or-api-unavailable"}')
        return 1
    print(json.dumps(result, ensure_ascii=True))
    return 0


if __name__ == "__main__":
    sys.exit(main())
