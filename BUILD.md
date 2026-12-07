# Building MotionLock Studio

## Prerequisites

- **OS:** Windows 11 (x64)
- **SDK:** .NET 10 SDK (`10.0.404` or later)
- **IDE (optional):** Visual Studio 2022/2026 or Visual Studio Code

## Build Solution (Release)

```powershell
dotnet build .\MotionLockStudio.sln -c Release
```

The build produces:
- `MotionLockStudio\bin\Release\net10.0-windows\MotionLockStudio.exe`
- `MotionLockStudio\bin\Release\net10.0-windows\MotionLockStudio.scr` (automatic post-build copy for screensaver testing)

## Run Tests

```powershell
dotnet test .\MotionLockStudio.sln -c Release
```

## Publish Self-Contained x64 Release

```powershell
dotnet publish .\MotionLockStudio\MotionLockStudio.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o .\artifacts\publish
```

> **Code Signing Note:** The generated `.exe` and `.scr` binaries are **not digitally signed**. For production distribution, sign the binaries using `signtool.exe` with a trusted EV or organization code-signing certificate.
