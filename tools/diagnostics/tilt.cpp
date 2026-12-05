#define wWinMain UnusedMapperEntry
#include "../../src/mapper/mapper.cpp"
#undef wWinMain
#include <cstdio>
#include <share.h>

int main() {
    std::FILE* file = _fsopen("tilt.csv", "w", _SH_DENYNO);
    if (!file) return 1;
    std::fputs("ms,tilt,frets,whammy,b0,b1,b4,b7,b8,b9,b10,b11,b12,b13,bytes\n", file);
    std::fflush(file);
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    Mapper mapper;
    auto module = LoadLibraryExW(L"GameInput.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    auto create = module ? reinterpret_cast<decltype(&GameInputCreate)>(GetProcAddress(module, "GameInputCreate")) : nullptr;
    if (!create || FAILED(create(mapper.api.GetAddressOf()))) return 2;
    mapper.api->SetFocusPolicy(GameInputDefaultFocusPolicy);
    GameInputCallbackToken token{};
    if (FAILED(mapper.api->RegisterDeviceCallback(nullptr, GameInputKindRawDeviceReport, GameInputDeviceConnected,
        GameInputBlockingEnumeration, &mapper, deviceChanged, &token))) return 3;
    auto start = GetTickCount64();
    uint64_t lastTimestamp = 0;
    while (GetTickCount64() - start < 600000) {
        ComPtr<IGameInputDevice> device;
        { std::lock_guard<std::mutex> guard(mapper.deviceLock); device = mapper.guitar; }
        ComPtr<IGameInputReading> reading;
        ComPtr<IGameInputRawDeviceReport> report;
        uint8_t bytes[64]{};
        if (device && SUCCEEDED(mapper.api->GetCurrentReading(GameInputKindRawDeviceReport, device.Get(), &reading))
            && reading->GetTimestamp() != lastTimestamp && reading->GetRawReport(&report)
            && report->GetRawData(sizeof(bytes), bytes) >= 7) {
            lastTimestamp = reading->GetTimestamp();
            std::fprintf(file, "%llu,%u,%u,%u,%u,%u,%u,%u,%u,%u,%u,%u,%u,%u,%u\n", GetTickCount64()-start,
                bytes[2], (bytes[5]|bytes[6]) & 31, bytes[3], bytes[0], bytes[1], bytes[4], bytes[7],
                bytes[8], bytes[9], bytes[10], bytes[11], bytes[12], bytes[13], (unsigned)report->GetRawDataSize());
            std::fflush(file);
        }
        Sleep(20);
    }
    mapper.api->UnregisterCallback(token, UINT64_MAX);
    std::fclose(file);
    return 0;
}
