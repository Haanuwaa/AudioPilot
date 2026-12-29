# Settings round-trip fixtures

`1.0.0.json` exercises the current settings schema. Its synthetic device IDs,
non-default options, hotkeys, and routines are test data only.

Keep the fixture independent of the serializer so the tests can catch dropped
properties and unexpected changes to the saved format.

`SettingsCompatibilityTests` exercise loading, saving, repeated loading, backup
recovery and preservation, and both import modes without touching real audio or user settings.
