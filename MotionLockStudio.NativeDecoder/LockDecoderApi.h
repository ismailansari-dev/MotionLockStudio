#pragma once

#include <cstdint>

#ifdef MOTIONLOCKDECODER_EXPORTS
#define MLS_API __declspec(dllexport)
#else
#define MLS_API __declspec(dllimport)
#endif

extern "C" {

typedef void* MlsDecoderHandle;

struct MlsDecoderConfig
{
    int32_t targetWidth;
    int32_t targetHeight;
    int32_t hardwareDecode;
    int32_t loop;
};

struct MlsFrameInfo
{
    int32_t width;
    int32_t height;
    int32_t strideBytes;
    int64_t timestampMs;
    int32_t endOfStream;
};

// Opens an H.264 MP4 (or Media Foundation supported video) for muted BGRA32 frame decoding.
// Returns 0 on success, non-zero HRESULT/Win32 code on failure.
MLS_API int32_t __stdcall mls_decoder_open(
    const wchar_t* videoPath,
    const MlsDecoderConfig* config,
    MlsDecoderHandle* outHandle,
    wchar_t* errBuf,
    int32_t errBufChars);

// Reads the next decoded BGRA32 frame into caller-owned outBgraBuffer.
// Returns 0 on success (check outInfo->endOfStream), >0 if cancelled/EOS, <0 on error.
MLS_API int32_t __stdcall mls_decoder_read_frame(
    MlsDecoderHandle handle,
    uint8_t* outBgraBuffer,
    int32_t bufferBytes,
    MlsFrameInfo* outInfo);

// Rewinds stream position to 0. Returns 0 on success.
MLS_API int32_t __stdcall mls_decoder_rewind(MlsDecoderHandle handle);

// Signals cancellation so active/subsequent reads exit promptly.
MLS_API void __stdcall mls_decoder_cancel(MlsDecoderHandle handle);

// Deterministic cleanup of Media Foundation reader and COM/MF state.
MLS_API void __stdcall mls_decoder_close(MlsDecoderHandle handle);

}
