# Third-Party Notices

MotionLock Studio is licensed under the MIT License (`LICENSE`). It dynamically consumes the following third-party NuGet packages, each governed by its respective license:

| Package | Version | License | Usage |
| :--- | :--- | :--- | :--- |
| `LibVLCSharp` | `3.10.2` | **LGPL-2.1-only** | .NET bindings for LibVLC (dynamic NuGet reference) |
| `LibVLCSharp.WPF` | `3.10.2` | **LGPL-2.1-only** | WPF `VideoView` control (dynamic NuGet reference) |
| `VideoLAN.LibVLC.Windows` | `3.0.24` | **LGPL-2.1+** (VLC runtime) | Native LibVLC binaries (`libvlc.dll`, `libvlccore.dll`, plugins) |
| `xunit` | `2.9.3` | **Apache-2.0** | Unit test framework (test project only) |
| `xunit.runner.visualstudio` | `3.1.4` | **Apache-2.0** | Visual Studio / `dotnet test` adapter (test project only) |
| `Microsoft.NET.Test.Sdk` | `17.14.1` | **MIT** | .NET test host (test project only) |
| `coverlet.collector` | `6.0.4` | **MIT** | Code coverage collector (test project only) |

## License Compatibility Note

- MotionLock Studio does **not** copy or incorporate any GPL-3.0 source code from external Windhawk mods or third-party repositories.
- `LibVLCSharp` and `VideoLAN.LibVLC.Windows` are used as unmodified, dynamically linked NuGet dependencies under LGPL-2.1, preserving end-user ability to replace the dynamic `libvlc` libraries.
