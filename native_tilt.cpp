#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <xinput.h>
#include <array>
#include <mutex>
#include <string>
#include "controls.h"

extern "C" IMAGE_DOS_HEADER __ImageBase;

namespace {
struct Backend {
    decltype(&XInputGetState) state = nullptr;
    decltype(&XInputGetCapabilities) caps = nullptr;
    void (WINAPI *enable)(BOOL) = nullptr;

    Backend() {
        wchar_t path[32768];
        const DWORD size = GetModuleFileNameW(reinterpret_cast<HMODULE>(&__ImageBase), path, ARRAYSIZE(path));
        if (!size || size == ARRAYSIZE(path)) return;
        const std::wstring ownPath(path, size);
        const auto filename = ownPath.substr(0, ownPath.find_last_of(L"\\/") + 1) + L"RiffmasterXInputBackend.dll";
        auto lib = LoadLibraryExW(filename.c_str(), nullptr,
                                 LOAD_LIBRARY_SEARCH_DLL_LOAD_DIR | LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!lib) lib = LoadLibraryExW(L"xinput1_4.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
        if (!lib) return;
        state = reinterpret_cast<decltype(state)>(GetProcAddress(lib, "XInputGetState"));
        caps = reinterpret_cast<decltype(caps)>(GetProcAddress(lib, "XInputGetCapabilities"));
        enable = reinterpret_cast<decltype(enable)>(GetProcAddress(lib, "XInputEnable"));
    }
};

Backend& backend() {
    static Backend value;
    return value;
}

struct Slot {
    bool classified = false;
    bool guitar = false;
    bool up = false;
};
std::mutex tiltLock;
std::array<Slot, XUSER_MAX_COUNT> slots{};
}

extern "C" DWORD WINAPI ReadState(DWORD index, XINPUT_STATE* output) {
    if (!output || index >= slots.size()) return ERROR_BAD_ARGUMENTS;
    auto& lib = backend();
    if (!lib.state) return ERROR_DEVICE_NOT_CONNECTED;
    std::lock_guard<std::mutex> lock(tiltLock);
    auto& slot = slots[index];
    const DWORD result = lib.state(index, output);
    if (result != ERROR_SUCCESS) {
        slot = {};
        return result;
    }
    if (!slot.classified && lib.caps) {
        XINPUT_CAPABILITIES caps{};
        slot.classified = lib.caps(index, 0, &caps) == ERROR_SUCCESS;
        slot.guitar = slot.classified && caps.SubType == XINPUT_DEVSUBTYPE_GUITAR_ALTERNATE;
    }
    if (slot.guitar) {
        // Santroller maps the Riffmaster tilt byte to the positive right Y axis.
        // Present a full-strength lift as soon as it crosses the calibrated level.
        SHORT& tilt = output->Gamepad.sThumbRY;
        slot.up = tilt >= ((slot.up ? gh3::tiltRelease : gh3::tiltTrigger) * 128);
        tilt = slot.up ? 32767 : 0;
    }
    return result;
}

extern "C" DWORD WINAPI ReadCapabilities(DWORD index, DWORD flags, XINPUT_CAPABILITIES* output) {
    auto& lib = backend();
    return lib.caps ? lib.caps(index, flags, output) : ERROR_DEVICE_NOT_CONNECTED;
}

extern "C" void WINAPI EnableInput(BOOL enabled) {
    auto& lib = backend();
    if (lib.enable) lib.enable(enabled);
    if (!enabled) {
        std::lock_guard<std::mutex> lock(tiltLock);
        slots = {};
    }
}
