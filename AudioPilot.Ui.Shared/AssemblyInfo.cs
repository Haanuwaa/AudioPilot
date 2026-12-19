using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
[assembly: ThemeInfo(
    ResourceDictionaryLocation.None,
    ResourceDictionaryLocation.SourceAssembly
)]
[assembly: InternalsVisibleTo("AudioPilot")]
[assembly: InternalsVisibleTo("AudioPilot.Updater")]
[assembly: InternalsVisibleTo("AudioPilot.Tests")]
[assembly: InternalsVisibleTo("AudioPilot.Benchmarks")]
