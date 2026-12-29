"""Offline tests. No mixer, network access or system audio changes required."""

from contextlib import redirect_stderr, redirect_stdout
import ctypes as ct
from io import StringIO
import json
from pathlib import PureWindowsPath
import unittest
from unittest.mock import patch

import probe


class Mixer:
    """Simulate the vendor's stdcall exports, including out parameters."""

    def __init__(self, edition=2, login=0, logout=0):
        self.logins = self.logouts = 0
        self.edition = edition
        self.version = 0x02010509
        self.changes = iter([1, 0])
        self.changed = 0
        self.assignments = []
        self.labels = []
        self.value = lambda key: 1 if key.endswith(".B1") else 0

        def enter():
            self.logins += 1
            return login

        def leave():
            self.logouts += 1
            return logout

        def dirty():
            self.changed += 1
            return next(self.changes, 0)

        def get_type(out):
            out[0] = self.edition
            return 0

        def get_version(out):
            out[0] = self.version
            return 0

        def get_float(key, out):
            self.assignments.append(key.decode())
            value = self.value(key.decode())
            if value is None:
                return -3
            out[0] = value
            return 0

        def get_text(key, out):
            self.labels.append(key.decode())
            text = ct.create_unicode_buffer("通話")
            ct.memmove(out, text, ct.sizeof(text))
            return 0

        stdcall = getattr(ct, "WINFUNCTYPE", ct.CFUNCTYPE)
        no_args = stdcall(ct.c_int32)
        integer = stdcall(ct.c_int32, ct.POINTER(ct.c_int32))
        self.VBVMR_Login = no_args(enter)
        self.VBVMR_Logout = no_args(leave)
        self.VBVMR_IsParametersDirty = no_args(dirty)
        self.VBVMR_GetVoicemeeterType = integer(get_type)
        self.VBVMR_GetVoicemeeterVersion = integer(get_version)
        self.VBVMR_GetParameterFloat = stdcall(ct.c_int32, ct.c_char_p, ct.POINTER(ct.c_float))(get_float)
        self.VBVMR_GetParameterStringW = stdcall(ct.c_int32, ct.c_char_p, ct.POINTER(ct.c_wchar))(get_text)
        probe.bind(self)


class ProbeTests(unittest.TestCase):
    def test_architecture_and_registered_installation_only(self):
        root = PureWindowsPath(r"C:\Program Files (x86)")
        folder = root / "VB" / "Voicemeeter"
        good = f'"{folder}\\uninstall.exe"'
        for platform, expected in [("win32", "VoicemeeterRemote.dll"), ("win-amd64", "VoicemeeterRemote64.dll")]:
            self.assertEqual(probe.registered_library(good, [root], platform), folder / expected)
        with self.assertRaisesRegex(probe.Unavailable, "unsupported-process"):
            probe.registered_library(good, [root], "win-arm64")
        for path in [r"VB\Voicemeeter\x.exe", r"\\server\share\VB\Voicemeeter\x.exe", r"C:\Users\Public\x.exe",
                     good + " /silent", str(folder / ".." / "Voicemeeter" / "x.exe")]:
            with self.assertRaisesRegex(probe.Unavailable, "unsupported-install-location"):
                probe.registered_library(path, [root], "win-amd64")

    def test_discovery_never_loads_a_library(self):
        output = StringIO()
        with patch("sys.argv", ["probe.py"]), patch.object(probe, "discover", return_value="private"), \
                patch.object(ct, "WinDLL", create=True) as load, redirect_stdout(output):
            self.assertEqual(0, probe.main())
            load.assert_not_called()
        self.assertEqual({"status": "library-found"}, json.loads(output.getvalue()))

    def test_layouts_and_duplicate_labels_do_not_change_routing(self):
        for edition, count, buses in [(1, 3, "A1 B1"), (2, 5, "A1 A2 A3 B1 B2"), (3, 8, "A1 A2 A3 A4 A5 B1 B2 B3")]:
            api = Mixer(edition)
            report = probe.inspect(api, True)
            self.assertEqual(report["version"], "2.1.5.9")
            self.assertEqual([row["bus"] for row in report["buses"]], buses.split())
            self.assertEqual(report["strips"], [
                {"index": i, "label": "通話", "assigned": ["B1"]} for i in range(count)
            ])
            self.assertEqual(set(api.labels), {f"Bus[{i}].Label" for i in range(len(buses.split()))}
                             | {f"Strip[{i}].Label" for i in range(count)})
            self.assertEqual(set(api.assignments), {f"Strip[{i}].{b}" for i in range(count) for b in buses.split()})
            self.assertEqual((api.logins, api.logouts), (1, 1))

    def test_read_again_if_assignments_change_and_do_not_read_labels_by_default(self):
        api = Mixer()
        api.value = lambda key: int(key.endswith(".A3") and api.changed > 1)
        report = probe.inspect(api)
        self.assertEqual(report["strips"][0], {"index": 0, "assigned": ["A3"]})
        self.assertEqual(api.labels, [])
        self.assertGreaterEqual(api.changed, 4)

    def test_single_route_uses_edition_specific_bus_indices_and_only_requested_controls(self):
        for edition, strip, bus, index in [(1, 3, "B1", 1), (2, 4, "B1", 3), (3, 8, "B3", 7)]:
            with self.subTest(edition=edition):
                api = Mixer(edition)
                api.value = lambda key: int(key in {f"Strip[{strip - 1}].{bus}", f"Bus[{index}].mode.normal"})
                report = probe.inspect(api, route=(strip, bus))
                self.assertEqual(report["checks"], [])
                self.assertTrue(report["assigned"])
                self.assertEqual(report["bus"]["id"], bus)
                self.assertEqual(api.labels, [])
                self.assertEqual(set(api.assignments), {
                    f"Strip[{strip - 1}].{bus}", f"Strip[{strip - 1}].Mute", f"Bus[{index}].Mute",
                    f"Bus[{index}].mode.normal", f"Bus[{index}].mode.Composite",
                    *(f"Strip[{n}].Solo" for n in range(probe.LAYOUTS[edition][1])),
                })

    def test_assigned_send_can_be_muted_or_affected_by_other_solos(self):
        api = Mixer()
        api.value = lambda key: int(key in {"Strip[3].B1", "Strip[3].Mute", "Strip[1].Solo",
                                            "Bus[3].Mute", "Bus[3].mode.normal"})
        report = probe.inspect(api, route=(4, "B1"))
        self.assertTrue(report["assigned"])
        self.assertEqual(report["soloStrips"], [2])
        self.assertEqual(report["checks"], ["strip-muted", "bus-muted", "check-other-solos"])
        self.assertEqual(api.labels, [])

    def test_composite_sends_and_multiple_solos_do_not_claim_audibility(self):
        api = Mixer()
        api.value = lambda key: int(key.endswith(".Solo") or key == "Bus[4].mode.Composite")
        report = probe.inspect(api, labels=True, route=(5, "B2"))
        self.assertEqual(report["checks"], ["check-composite-patch", "send-off"])
        self.assertEqual(set(api.labels), {"Strip[4].Label", "Bus[4].Label"})
        self.assertNotIn("audible", report)

    def test_route_command_reads_just_the_selected_send_and_suppresses_labels(self):
        output = StringIO()
        api = Mixer()
        api.value = lambda key: int(key in {"Strip[3].B1", "Bus[3].Mute", "Bus[3].mode.normal"})
        with patch("sys.argv", ["probe.py", "--inspect", "--route", "4", "b1"]), \
                patch.object(probe, "discover", return_value="private"), \
                patch.object(ct, "WinDLL", create=True, return_value=api) as load, redirect_stdout(output):
            self.assertEqual(0, probe.main())
        load.assert_called_once_with("private", winmode=0x800)
        report = json.loads(output.getvalue())
        self.assertEqual(report["checks"], ["bus-muted"])
        self.assertEqual(report["strip"]["number"], 4)
        self.assertNotIn("private", output.getvalue())
        self.assertEqual(api.labels, [])
        self.assertEqual((api.logins, api.logouts), (1, 1))

    def test_invalid_route_before_dll_load_and_unsupported_edition_before_control_reads(self):
        for args in [["--route", "1", "A1"], ["--inspect", "--route", "0", "A1"],
                     ["--inspect", "--route", "2", "A1.Mute"]]:
            with patch("sys.argv", ["probe.py", *args]), patch.object(probe, "discover") as discover, \
                    redirect_stderr(StringIO()), self.assertRaises(SystemExit) as error:
                probe.main()
            self.assertEqual(error.exception.code, 2)
            discover.assert_not_called()
        for route in [(4, "A1"), (1, "A2")]:
            api = Mixer(edition=1)
            with self.assertRaisesRegex(probe.Unavailable, "route-unavailable"):
                probe.inspect(api, route=route)
            self.assertEqual(api.assignments, [])
            self.assertEqual(api.logouts, 1)

    def test_changed_route_and_unreadable_control(self):
        api = Mixer()
        api.value = lambda key: int(key == "Strip[3].Mute" and api.changed > 1)
        report = probe.inspect(api, route=(4, "A2"))
        self.assertEqual(report["checks"], ["check-bus-mode", "send-off", "strip-muted"])
        self.assertGreaterEqual(api.changed, 4)
        api = Mixer()
        api.value = lambda key: None if key == "Bus[1].Mute" else 0
        with self.assertRaisesRegex(probe.Unavailable, "control-unavailable"):
            probe.inspect(api, route=(4, "A2"))
        self.assertEqual(api.logouts, 1)

    def test_no_login_or_read_on_missing_export(self):
        api = Mixer()
        del api.VBVMR_GetParameterFloat
        with self.assertRaises(AttributeError):
            probe.bind(api)
        self.assertEqual((api.logins, api.logouts), (0, 0))

    def test_failed_login_and_absent_mixer(self):
        for code, error, logouts in [(-1, "login-failed", 0), (1, "server-unreachable", 1)]:
            api = Mixer(login=code)
            api.changes = iter([-2] * 7)
            with patch.object(probe.time, "sleep"), self.assertRaisesRegex(probe.Unavailable, error):
                probe.inspect(api)
            self.assertEqual((api.logins, api.logouts, api.changed), (1, logouts, 7 if code == 1 else 0))

    def test_login_can_precede_server_readiness(self):
        api = Mixer(login=1)
        api.changes = iter([-2] * 6 + [1, 0, 0])
        with patch.object(probe.time, "sleep"):
            self.assertEqual(probe.inspect(api)["edition"], "Banana")
        self.assertEqual((api.logins, api.logouts, api.changed), (1, 1, 9))

    def test_invalid_read_or_disconnect_never_returns_a_partial_snapshot(self):
        for invalid in [0.5, float("nan"), None]:
            api = Mixer()
            api.value = lambda key: invalid if key == "Strip[4].B2" else 0
            with self.assertRaisesRegex(probe.Unavailable, "assignment-unavailable"):
                probe.inspect(api)
            self.assertEqual(api.logouts, 1)
        for api, error in [(Mixer(4), "unknown-edition"), (Mixer(logout=-1), "logout-failed"),
                           (Mixer(), "disconnected"), (Mixer(), "unstable-snapshot")]:
            if error == "disconnected":
                api.changes = iter([1, 0, -2, 0])
            elif error == "unstable-snapshot":
                api.changes = iter([1] * 12)
            with patch.object(probe.time, "sleep") as sleep, self.assertRaisesRegex(probe.Unavailable, error):
                probe.inspect(api)
            if error == "unstable-snapshot":
                self.assertEqual(sleep.call_count, 9)
            self.assertEqual(api.logouts, 1)
            self.assertLessEqual(api.changed, 10)


if __name__ == "__main__":
    unittest.main()
