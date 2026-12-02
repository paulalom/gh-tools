#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <audioclient.h>
#include <audioclientactivationparams.h>
#include <mmdeviceapi.h>
#include <wrl.h>
#include <array>
#include <algorithm>

using namespace Microsoft::WRL;
struct Event {
    HANDLE value = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    ~Event() { if (value) CloseHandle(value); }
};

class Activation final : public RuntimeClass<RuntimeClassFlags<ClassicCom>,
    IActivateAudioInterfaceCompletionHandler, FtmBase> {
public:
    Event ready;
    ComPtr<IAudioClient> client;
    HRESULT status = E_PENDING;
    STDMETHODIMP ActivateCompleted(IActivateAudioInterfaceAsyncOperation* operation) override {
        HRESULT activated = E_FAIL;
        ComPtr<IUnknown> result;
        status = operation->GetActivateResult(&activated, &result);
        if (SUCCEEDED(status)) status = activated;
        if (SUCCEEDED(status)) status = result.As(&client);
        SetEvent(ready.value);
        return S_OK;
    }
};

using Receive = void (__stdcall *)(const short*, int, DWORD, int);
using ReceiveStereo = BOOL (__stdcall *)(const void*, int, UINT64, int);
static HRESULT listen(DWORD pid, HANDLE stop, Receive receive, ReceiveStereo stereoReceive) {
    AUDIOCLIENT_ACTIVATION_PARAMS params{};
    params.ActivationType = AUDIOCLIENT_ACTIVATION_TYPE_PROCESS_LOOPBACK;
    params.ProcessLoopbackParams.TargetProcessId = pid;
    params.ProcessLoopbackParams.ProcessLoopbackMode = PROCESS_LOOPBACK_MODE_INCLUDE_TARGET_PROCESS_TREE;
    PROPVARIANT blob{};
    blob.vt = VT_BLOB;
    blob.blob.cbSize = sizeof(params);
    blob.blob.pBlobData = reinterpret_cast<BYTE*>(&params);
    auto activation = Make<Activation>();
    if (!activation || !activation->ready.value) return E_OUTOFMEMORY;
    ComPtr<IActivateAudioInterfaceAsyncOperation> operation;
    HRESULT hr = ActivateAudioInterfaceAsync(VIRTUAL_AUDIO_DEVICE_PROCESS_LOOPBACK, __uuidof(IAudioClient),
        &blob, activation.Get(), &operation);
    if (FAILED(hr)) return hr;
    HANDLE handles[] = {stop, activation->ready.value};
    if (WaitForMultipleObjects(2, handles, FALSE, 10000) != WAIT_OBJECT_0 + 1) return S_FALSE;
    if (FAILED(activation->status)) return activation->status;
    auto client = activation->client;
    WAVEFORMATEX fmt{WAVE_FORMAT_PCM, 2, 44100, 176400, 4, 16, 0};
    hr = client->Initialize(AUDCLNT_SHAREMODE_SHARED, AUDCLNT_STREAMFLAGS_LOOPBACK |
        AUDCLNT_STREAMFLAGS_EVENTCALLBACK | AUDCLNT_STREAMFLAGS_AUTOCONVERTPCM, 0, 0, &fmt, nullptr);
    if (FAILED(hr)) return hr;
    Event packets;
    if (!packets.value) return E_OUTOFMEMORY;
    ComPtr<IAudioCaptureClient> capture;
    if (FAILED(hr = client->GetService(IID_PPV_ARGS(&capture))) ||
        FAILED(hr = client->SetEventHandle(packets.value)) || FAILED(hr = client->Start())) return hr;
    handles[1] = packets.value;
    std::array<short, 4096> mono{};
    int sum = 0, phase = 0;
    bool streaming = true;
    LARGE_INTEGER frequency{};
    QueryPerformanceFrequency(&frequency);
    while (streaming && WaitForMultipleObjects(2, handles, FALSE, INFINITE) == WAIT_OBJECT_0 + 1) {
        UINT32 frames = 0;
        while (SUCCEEDED(hr = capture->GetNextPacketSize(&frames)) && frames) {
            BYTE* bytes = nullptr; DWORD flags = 0; UINT64 qpc = 0;
            if (FAILED(hr = capture->GetBuffer(&bytes, &frames, &flags, nullptr, &qpc))) break;
            bool gap = (flags & AUDCLNT_BUFFERFLAGS_DATA_DISCONTINUITY) != 0;
            LARGE_INTEGER counter{}; QueryPerformanceCounter(&counter);
            if (stereoReceive) {
                if ((flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR) || !qpc)
                    qpc = static_cast<UINT64>(counter.QuadPart * 10000000.0 / frequency.QuadPart) -
                          static_cast<UINT64>(frames) * 10000000 / 44100;
                streaming = stereoReceive((flags & AUDCLNT_BUFFERFLAGS_SILENT) ? nullptr : bytes, frames, qpc, gap ? 1 : 0);
                if (FAILED(hr = capture->ReleaseBuffer(frames)) || !streaming) break;
                continue;
            }
            if (gap) { sum = 0; phase = 0; }
            const double lag = counter.QuadPart * 1000.0 / frequency.QuadPart - qpc / 10000.0;
            DWORD packetStart = GetTickCount() - static_cast<DWORD>(std::clamp(lag, 0.0, 2000.0));
            if ((flags & AUDCLNT_BUFFERFLAGS_TIMESTAMP_ERROR) || !qpc) packetStart = GetTickCount() - frames * 1000 / 44100;
            const short* stereo = reinterpret_cast<const short*>(bytes);
            int n = 0;
            for (UINT32 i = 0; i < frames; ++i) {
                if (!(flags & AUDCLNT_BUFFERFLAGS_SILENT)) sum += stereo[2*i] + stereo[2*i + 1];
                if (++phase == 4) { mono[n++] = static_cast<short>(sum / 8); sum = phase = 0; }
                if (n && (n == static_cast<int>(mono.size()) || i + 1 == frames)) {
                    receive(mono.data(), n, packetStart + (i + 1) * 1000 / 44100, gap ? 1 : 0);
                    n = 0; gap = false;
                }
            }
            if (FAILED(hr = capture->ReleaseBuffer(frames))) break;
        }
        if (FAILED(hr)) break;
    }
    client->Stop();
    return hr;
}

extern "C" __declspec(dllexport) HRESULT __stdcall ListenToGame(DWORD pid, HANDLE stop, Receive receive) {
    if (!pid || !stop || !receive) return E_INVALIDARG;
    HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(hr)) return hr;
    hr = listen(pid, stop, receive, nullptr);
    CoUninitialize();
    return hr;
}

extern "C" __declspec(dllexport) HRESULT __stdcall ListenToGameStereo(DWORD pid, HANDLE stop, ReceiveStereo receive) {
    if (!pid || !stop || !receive) return E_INVALIDARG;
    HRESULT hr = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    if (FAILED(hr)) return hr;
    hr = listen(pid, stop, nullptr, receive);
    CoUninitialize();
    return hr;
}
