# MotionLockStudio.NativeDecoder (`MotionLockDecoder.dll`)

Standalone MIT-licensed C++20 Media Foundation frame decoder for H.264 MP4 videos.
Outputs muted, timestamped BGRA32 (`MFVideoFormat_RGB32`) frames via a clean C ABI (`LockDecoderApi.h`) compatible with `ILockScreenFrameSource`.

> **Scope Note:** This module is strictly a standalone frame decoder. It does **not** inject into `LogonUI.exe` or `LockApp.exe` and does **not** install any `SYSTEM` service or hook.

## Prerequisites

- Visual Studio 2022 / Build Tools (`v143` C++ x64 toolset)
- Windows 10/11 SDK (`10.0.26100.0` or compatible)

## Build (Release x64)

```powershell
& "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe" `
  .\MotionLockStudio.NativeDecoder\MotionLockDecoder.vcxproj `
  /p:Configuration=Release /p:Platform=x64 /m
```

Output: `MotionLockStudio.NativeDecoder\x64\Release\MotionLockDecoder.dll`

## C ABI Summary

- `mls_decoder_open(videoPath, config, outHandle, errBuf, errBufChars)` — Initializes COM/Media Foundation, disables audio streams, configures `MFVideoFormat_RGB32` output at `targetWidth × targetHeight`.
- `mls_decoder_read_frame(handle, outBgraBuffer, bufferBytes, outInfo)` — Decodes the next frame into caller-owned memory, reporting `timestampMs` and `endOfStream`.
- `mls_decoder_rewind(handle)` — Seeks back to `0` for seamless looping.
- `mls_decoder_cancel(handle)` — Sets atomic cancellation flag for prompt stop.
- `mls_decoder_close(handle)` — Releases `IMFSourceReader`, calls `MFShutdown()` and `CoUninitialize()`.
