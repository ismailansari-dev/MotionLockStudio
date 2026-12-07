#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <mfapi.h>
#include <mfidl.h>
#include <mfreadwrite.h>
#include <mferror.h>
#include <wrl/client.h>

#include <atomic>
#include <cstring>
#include <cwchar>
#include <new>

#ifndef MOTIONLOCKDECODER_EXPORTS
#define MOTIONLOCKDECODER_EXPORTS
#endif
#include "LockDecoderApi.h"

#pragma comment(lib, "mfplat.lib")
#pragma comment(lib, "mfreadwrite.lib")
#pragma comment(lib, "mfuuid.lib")
#pragma comment(lib, "ole32.lib")

using Microsoft::WRL::ComPtr;

constexpr DWORD kFirstVideoStream = static_cast<DWORD>(MF_SOURCE_READER_FIRST_VIDEO_STREAM);
constexpr DWORD kAllStreams = static_cast<DWORD>(MF_SOURCE_READER_ALL_STREAMS);

namespace {

struct DecoderInstance
{
    ComPtr<IMFSourceReader> reader;
    int32_t width = 0;
    int32_t height = 0;
    int32_t stride = 0;
    bool loop = true;
    bool comInitialized = false;
    bool mfStarted = false;
    std::atomic<bool> cancelled{ false };

    ~DecoderInstance()
    {
        reader.Reset();
        if (mfStarted)
        {
            MFShutdown();
            mfStarted = false;
        }
        if (comInitialized)
        {
            CoUninitialize();
            comInitialized = false;
        }
    }
};

void WriteError(wchar_t* buf, int32_t chars, const wchar_t* msg, HRESULT hr)
{
    if (!buf || chars <= 0) return;
    _snwprintf_s(buf, static_cast<size_t>(chars), _TRUNCATE, L"%s (HRESULT=0x%08X)", msg, static_cast<unsigned>(hr));
}

HRESULT ConfigureVideoOutput(IMFSourceReader* reader, int32_t reqW, int32_t reqH, int32_t& outW, int32_t& outH)
{
    ComPtr<IMFMediaType> outType;
    HRESULT hr = MFCreateMediaType(&outType);
    if (FAILED(hr)) return hr;

    hr = outType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video);
    if (FAILED(hr)) return hr;

    hr = outType->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32);
    if (FAILED(hr)) return hr;

    if (reqW > 0 && reqH > 0)
    {
        MFSetAttributeSize(outType.Get(), MF_MT_FRAME_SIZE, static_cast<UINT32>(reqW), static_cast<UINT32>(reqH));
    }

    hr = reader->SetCurrentMediaType(kFirstVideoStream, nullptr, outType.Get());
    if (FAILED(hr) && reqW > 0 && reqH > 0)
    {
        // Fallback: negotiate native frame size if transform rejects forced resize.
        ComPtr<IMFMediaType> fallbackType;
        if (SUCCEEDED(MFCreateMediaType(&fallbackType)) &&
            SUCCEEDED(fallbackType->SetGUID(MF_MT_MAJOR_TYPE, MFMediaType_Video)) &&
            SUCCEEDED(fallbackType->SetGUID(MF_MT_SUBTYPE, MFVideoFormat_RGB32)))
        {
            hr = reader->SetCurrentMediaType(kFirstVideoStream, nullptr, fallbackType.Get());
        }
    }
    if (FAILED(hr)) return hr;

    ComPtr<IMFMediaType> actualType;
    hr = reader->GetCurrentMediaType(kFirstVideoStream, &actualType);
    if (FAILED(hr)) return hr;

    UINT32 w = 0, h = 0;
    hr = MFGetAttributeSize(actualType.Get(), MF_MT_FRAME_SIZE, &w, &h);
    if (FAILED(hr) || w == 0 || h == 0) return E_FAIL;

    outW = static_cast<int32_t>(w);
    outH = static_cast<int32_t>(h);
    return S_OK;
}

} // namespace

extern "C" {

MLS_API int32_t __stdcall mls_decoder_open(
    const wchar_t* videoPath,
    const MlsDecoderConfig* config,
    MlsDecoderHandle* outHandle,
    wchar_t* errBuf,
    int32_t errBufChars)
{
    if (!outHandle) return E_INVALIDARG;
    *outHandle = nullptr;

    if (!videoPath || videoPath[0] == L'\0' || !config)
    {
        WriteError(errBuf, errBufChars, L"Invalid decoder arguments", E_INVALIDARG);
        return E_INVALIDARG;
    }

    auto* inst = new (std::nothrow) DecoderInstance();
    if (!inst) return E_OUTOFMEMORY;

    inst->loop = config->loop != 0;

    HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (SUCCEEDED(hr))
    {
        inst->comInitialized = true;
    }
    else if (hr != RPC_E_CHANGED_MODE)
    {
        WriteError(errBuf, errBufChars, L"CoInitializeEx failed", hr);
        delete inst;
        return hr;
    }

    hr = MFStartup(MF_VERSION);
    if (FAILED(hr))
    {
        WriteError(errBuf, errBufChars, L"MFStartup failed", hr);
        delete inst;
        return hr;
    }
    inst->mfStarted = true;

    ComPtr<IMFAttributes> attrs;
    hr = MFCreateAttributes(&attrs, 2);
    if (SUCCEEDED(hr))
    {
        attrs->SetUINT32(MF_SOURCE_READER_ENABLE_ADVANCED_VIDEO_PROCESSING, TRUE);
        if (config->hardwareDecode != 0)
        {
            attrs->SetUINT32(MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, TRUE);
        }
    }

    hr = MFCreateSourceReaderFromURL(videoPath, attrs.Get(), &inst->reader);
    if (FAILED(hr))
    {
        WriteError(errBuf, errBufChars, L"MFCreateSourceReaderFromURL failed", hr);
        delete inst;
        return hr;
    }

    // Muted by design: disable audio and all other streams.
    inst->reader->SetStreamSelection(kAllStreams, FALSE);
    hr = inst->reader->SetStreamSelection(kFirstVideoStream, TRUE);
    if (FAILED(hr))
    {
        WriteError(errBuf, errBufChars, L"No video stream found", hr);
        delete inst;
        return hr;
    }

    hr = ConfigureVideoOutput(inst->reader.Get(), config->targetWidth, config->targetHeight, inst->width, inst->height);
    if (FAILED(hr))
    {
        WriteError(errBuf, errBufChars, L"Failed to configure RGB32 video output", hr);
        delete inst;
        return hr;
    }

    inst->stride = inst->width * 4;
    *outHandle = inst;
    return S_OK;
}

MLS_API int32_t __stdcall mls_decoder_read_frame(
    MlsDecoderHandle handle,
    uint8_t* outBgraBuffer,
    int32_t bufferBytes,
    MlsFrameInfo* outInfo)
{
    auto* inst = static_cast<DecoderInstance*>(handle);
    if (!inst || !inst->reader || !outBgraBuffer || !outInfo)
        return E_INVALIDARG;

    std::memset(outInfo, 0, sizeof(*outInfo));
    outInfo->width = inst->width;
    outInfo->height = inst->height;
    outInfo->strideBytes = inst->stride;

    const int32_t requiredBytes = inst->stride * inst->height;
    if (bufferBytes < requiredBytes)
        return HRESULT_FROM_WIN32(ERROR_INSUFFICIENT_BUFFER);

    if (inst->cancelled.load(std::memory_order_acquire))
        return 1; // Cancelled

    for (int attempt = 0; attempt < 4; ++attempt)
    {
        if (inst->cancelled.load(std::memory_order_acquire))
            return 1;

        DWORD streamIdx = 0;
        DWORD flags = 0;
        LONGLONG ts100ns = 0;
        ComPtr<IMFSample> sample;

        HRESULT hr = inst->reader->ReadSample(
            kFirstVideoStream,
            0,
            &streamIdx,
            &flags,
            &ts100ns,
            &sample);

        if (FAILED(hr))
            return hr;

        if (flags & MF_SOURCE_READERF_ENDOFSTREAM)
        {
            if (inst->loop)
            {
                if (FAILED(mls_decoder_rewind(handle)))
                    return E_FAIL;
                continue;
            }
            outInfo->endOfStream = 1;
            return 1;
        }

        if (!sample)
            continue;

        ComPtr<IMFMediaBuffer> buffer;
        hr = sample->ConvertToContiguousBuffer(&buffer);
        if (FAILED(hr)) return hr;

        BYTE* srcData = nullptr;
        DWORD maxLen = 0, curLen = 0;
        hr = buffer->Lock(&srcData, &maxLen, &curLen);
        if (FAILED(hr)) return hr;

        const DWORD copyBytes = (curLen >= static_cast<DWORD>(requiredBytes))
            ? static_cast<DWORD>(requiredBytes)
            : curLen;
        std::memcpy(outBgraBuffer, srcData, copyBytes);
        buffer->Unlock();

        outInfo->timestampMs = ts100ns / 10000;
        outInfo->endOfStream = 0;
        return S_OK;
    }

    return E_FAIL;
}

MLS_API int32_t __stdcall mls_decoder_rewind(MlsDecoderHandle handle)
{
    auto* inst = static_cast<DecoderInstance*>(handle);
    if (!inst || !inst->reader) return E_INVALIDARG;

    PROPVARIANT pos;
    PropVariantInit(&pos);
    pos.vt = VT_I8;
    pos.hVal.QuadPart = 0;
    HRESULT hr = inst->reader->SetCurrentPosition(GUID_NULL, pos);
    PropVariantClear(&pos);
    return hr;
}

MLS_API void __stdcall mls_decoder_cancel(MlsDecoderHandle handle)
{
    auto* inst = static_cast<DecoderInstance*>(handle);
    if (inst)
    {
        inst->cancelled.store(true, std::memory_order_release);
    }
}

MLS_API void __stdcall mls_decoder_close(MlsDecoderHandle handle)
{
    auto* inst = static_cast<DecoderInstance*>(handle);
    delete inst;
}

}
