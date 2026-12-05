#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <d3d11.h>
#include <dxgi1_2.h>
#include <windows.graphics.capture.interop.h>
#include <windows.graphics.directx.direct3d11.interop.h>
#include <winrt/Windows.Graphics.Capture.h>
#include <winrt/Windows.Graphics.DirectX.Direct3D11.h>
#include <winrt/Windows.Foundation.Metadata.h>

namespace {
using namespace winrt;
using namespace winrt::Windows::Graphics::Capture;
using namespace winrt::Windows::Graphics::DirectX;
using namespace winrt::Windows::Graphics::DirectX::Direct3D11;
using FrameReceiver = BOOL (WINAPI *)(const void*, int, int, int, std::int64_t);
struct Apartment {
    Apartment() { winrt::init_apartment(winrt::apartment_type::multi_threaded); }
    ~Apartment() { winrt::uninit_apartment(); }
};
struct Event {
    HANDLE handle = CreateEventW(nullptr, FALSE, FALSE, nullptr);
    ~Event() { if (handle) CloseHandle(handle); }
};

bool fullscreenGame(HWND window, HMONITOR monitor) {
    if (GetForegroundWindow() != window || IsIconic(window)) return false;
    MONITORINFO info{sizeof(info)};
    RECT client{};
    POINT corners[2]{};
    if (!GetMonitorInfoW(monitor, &info) || !GetClientRect(window, &client)) return false;
    corners[1] = {client.right, client.bottom};
    return ClientToScreen(window, &corners[0]) && ClientToScreen(window, &corners[1]) &&
        corners[0].x <= info.rcMonitor.left && corners[0].y <= info.rcMonitor.top &&
        corners[1].x >= info.rcMonitor.right && corners[1].y >= info.rcMonitor.bottom;
}

com_ptr<ID3D11Texture2D> stagingFor(ID3D11Device* device, int width, int height) {
    D3D11_TEXTURE2D_DESC desc{};
    desc.Width = width; desc.Height = height;
    desc.MipLevels = desc.ArraySize = desc.SampleDesc.Count = 1;
    desc.Format = DXGI_FORMAT_B8G8R8A8_UNORM;
    desc.Usage = D3D11_USAGE_STAGING;
    desc.CPUAccessFlags = D3D11_CPU_ACCESS_READ;
    com_ptr<ID3D11Texture2D> staging;
    check_hresult(device->CreateTexture2D(&desc, nullptr, staging.put()));
    return staging;
}

bool copyFrame(ID3D11DeviceContext* context, ID3D11Texture2D* source, ID3D11Texture2D* staging,
               int width, int height, std::int64_t time, FrameReceiver receive) {
    const D3D11_BOX area{0, 0, 0, static_cast<UINT>(width), static_cast<UINT>(height), 1};
    context->CopySubresourceRegion(staging, 0, 0, 0, 0, source, 0, &area);
    D3D11_MAPPED_SUBRESOURCE pixels{};
    check_hresult(context->Map(staging, 0, D3D11_MAP_READ, 0, &pixels));
    const BOOL keepGoing = receive(pixels.pData, width, height, static_cast<int>(pixels.RowPitch), time);
    context->Unmap(staging, 0);
    return keepGoing != FALSE;
}

HRESULT recordFullscreen(HWND window, HMONITOR monitor, HANDLE stop, FrameReceiver receive) {
    com_ptr<IDXGIFactory1> factory;
    check_hresult(CreateDXGIFactory1(IID_PPV_ARGS(factory.put())));
    com_ptr<IDXGIAdapter1> owningAdapter;
    com_ptr<IDXGIOutput1> output;
    for (UINT a = 0; !output; ++a) {
        com_ptr<IDXGIAdapter1> adapter;
        HRESULT hr = factory->EnumAdapters1(a, adapter.put());
        if (hr == DXGI_ERROR_NOT_FOUND) break;
        check_hresult(hr);
        for (UINT i = 0; ; ++i) {
            com_ptr<IDXGIOutput> candidate;
            hr = adapter->EnumOutputs(i, candidate.put());
            if (hr == DXGI_ERROR_NOT_FOUND) break;
            check_hresult(hr);
            DXGI_OUTPUT_DESC desc{};
            if (SUCCEEDED(candidate->GetDesc(&desc)) && desc.Monitor == monitor) {
                output = candidate.as<IDXGIOutput1>();
                owningAdapter = adapter;
                break;
            }
        }
    }
    if (!output) return DXGI_ERROR_NOT_FOUND;
    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    check_hresult(D3D11CreateDevice(owningAdapter.get(), D3D_DRIVER_TYPE_UNKNOWN, nullptr,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, device.put(), nullptr, context.put()));
    com_ptr<IDXGIOutputDuplication> duplication;
    check_hresult(output->DuplicateOutput(device.get(), duplication.put()));
    DXGI_OUTDUPL_DESC mode{};
    duplication->GetDesc(&mode);
    if (mode.Rotation != DXGI_MODE_ROTATION_IDENTITY && mode.Rotation != DXGI_MODE_ROTATION_UNSPECIFIED)
        return HRESULT_FROM_WIN32(ERROR_NOT_SUPPORTED);
    const int width = mode.ModeDesc.Width & ~1u, height = mode.ModeDesc.Height & ~1u;
    if (width < 2 || height < 2) return E_INVALIDARG;
    auto staging = stagingFor(device.get(), width, height);
    LARGE_INTEGER frequency{}, began{};
    QueryPerformanceFrequency(&frequency);
    QueryPerformanceCounter(&began);
    auto lastFrame = GetTickCount64();
    while (WaitForSingleObject(stop, 0) == WAIT_TIMEOUT && fullscreenGame(window, monitor)) {
        DXGI_OUTDUPL_FRAME_INFO info{};
        com_ptr<IDXGIResource> resource;
        const HRESULT hr = duplication->AcquireNextFrame(50, &info, resource.put());
        if (hr == DXGI_ERROR_WAIT_TIMEOUT) {
            if (GetTickCount64() - lastFrame > 5000) return HRESULT_FROM_WIN32(ERROR_TIMEOUT);
            continue;
        }
        if (FAILED(hr)) return hr;
        bool keepGoing = fullscreenGame(window, monitor);
        if (keepGoing && info.LastPresentTime.QuadPart >= began.QuadPart) {
            lastFrame = GetTickCount64();
            const auto time = static_cast<std::int64_t>(info.LastPresentTime.QuadPart * 10000000.0 / frequency.QuadPart);
            keepGoing = copyFrame(context.get(), resource.as<ID3D11Texture2D>().get(), staging.get(),
                                  width, height, time, receive);
        }
        check_hresult(duplication->ReleaseFrame());
        if (!keepGoing) break;
    }
    return S_OK;
}

HRESULT capture(HWND window, HANDLE stop, FrameReceiver receive) {
    auto monitor = MonitorFromWindow(window, MONITOR_DEFAULTTONULL);
    if (monitor && fullscreenGame(window, monitor)) return recordFullscreen(window, monitor, stop, receive);
    if (!GraphicsCaptureSession::IsSupported()) return HRESULT_FROM_WIN32(ERROR_NOT_SUPPORTED);
    auto factory = get_activation_factory<GraphicsCaptureItem, IGraphicsCaptureItemInterop>();
    GraphicsCaptureItem item{nullptr};
    check_hresult(factory->CreateForWindow(window, guid_of<GraphicsCaptureItem>(), put_abi(item)));
    auto size = item.Size();
    if (size.Width < 2 || size.Height < 2) return E_INVALIDARG;

    com_ptr<ID3D11Device> device;
    com_ptr<ID3D11DeviceContext> context;
    check_hresult(D3D11CreateDevice(nullptr, D3D_DRIVER_TYPE_HARDWARE, nullptr,
        D3D11_CREATE_DEVICE_BGRA_SUPPORT, nullptr, 0, D3D11_SDK_VERSION, device.put(), nullptr, context.put()));
    com_ptr<::IInspectable> bridge;
    check_hresult(CreateDirect3D11DeviceFromDXGIDevice(device.as<IDXGIDevice>().get(), bridge.put()));
    const auto graphicsDevice = bridge.as<IDirect3DDevice>();
    const auto pixelFormat = DirectXPixelFormat::B8G8R8A8UIntNormalized;
    Event nextFrame;
    if (!nextFrame.handle) return HRESULT_FROM_WIN32(GetLastError());
    auto pool = Direct3D11CaptureFramePool::CreateFreeThreaded(graphicsDevice, pixelFormat, 3, size);
    auto session = pool.CreateCaptureSession(item);
    auto subscription = pool.FrameArrived(auto_revoke, [event = nextFrame.handle](auto&&, auto&&) { SetEvent(event); });
    if (winrt::Windows::Foundation::Metadata::ApiInformation::IsPropertyPresent(
            L"Windows.Graphics.Capture.GraphicsCaptureSession", L"IsCursorCaptureEnabled"))
        session.IsCursorCaptureEnabled(false);

    com_ptr<ID3D11Texture2D> staging;
    session.StartCapture();
    auto timeWithoutFrames = GetTickCount64();
    HRESULT result = S_OK;
    const HANDLE waitFor[] = {stop, nextFrame.handle};
    while (IsWindow(window)) {
        const DWORD wake = WaitForMultipleObjects(2, waitFor, FALSE, 250);
        if (wake == WAIT_OBJECT_0) break;
        if (wake == WAIT_FAILED) return HRESULT_FROM_WIN32(GetLastError());
        auto frame = wake == WAIT_OBJECT_0 + 1 ? pool.TryGetNextFrame() : nullptr;
        if (!frame) {
            if (GetTickCount64() - timeWithoutFrames > 5000) {
                result = HRESULT_FROM_WIN32(ERROR_TIMEOUT);
                break;
            }
            continue;
        }
        timeWithoutFrames = GetTickCount64();
        while (auto newer = pool.TryGetNextFrame()) frame = newer;
        const auto current = frame.ContentSize();
        if (current.Width != size.Width || current.Height != size.Height) {
            if (staging || current.Width < 2 || current.Height < 2) break;
            size = current;
            frame.Close();
            pool.Recreate(graphicsDevice, pixelFormat, 3, size);
            continue;
        }
        const int width = size.Width & ~1, height = size.Height & ~1;
        if (!staging) staging = stagingFor(device.get(), width, height);
        auto access = frame.Surface().as<::Windows::Graphics::DirectX::Direct3D11::IDirect3DDxgiInterfaceAccess>();
        com_ptr<ID3D11Texture2D> texture;
        check_hresult(access->GetInterface(guid_of<ID3D11Texture2D>(), texture.put_void()));
        if (!copyFrame(context.get(), texture.get(), staging.get(), width, height,
                       frame.SystemRelativeTime().count(), receive)) break;
    }
    subscription.revoke();
    session.Close();
    pool.Close();
    return result;
}
}

extern "C" __declspec(dllexport) HRESULT WINAPI RecordWindow(HWND window, HANDLE stop, FrameReceiver receive) noexcept {
    if (!window || !stop || !receive) return E_INVALIDARG;
    try {
        const Apartment apartment;
        return capture(window, stop, receive);
    } catch (...) {
        return winrt::to_hresult();
    }
}
