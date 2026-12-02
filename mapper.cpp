#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#include <tlhelp32.h>
#include <msi.h>
#include <GameInput.h>
#include <wrl/client.h>
#include <mmsystem.h>
#include <algorithm>
#include <atomic>
#include <mutex>
#include <string>
#include <thread>
#include "controls.h"
#include "input_event.h"

#pragma comment(lib, "msi.lib")
#pragma comment(lib, "winmm.lib")
#pragma comment(lib, "user32.lib")
#pragma comment(lib, "gdi32.lib")

using Microsoft::WRL::ComPtr;
using namespace gh3;
constexpr wchar_t title[] = L"Riffmaster for Guitar Hero III";
enum class Status { Waiting, Background, Ready, Native, Blocked };

struct Mapper {
    std::wstring gamePath;
    ComPtr<IGameInput> api;
    std::mutex deviceLock;
    ComPtr<IGameInputDevice> guitar;
    std::atomic<bool> stop{false};
    std::atomic<Status> status{Status::Waiting};
    std::atomic<unsigned> presses{0};
    std::atomic<unsigned> powerPresses{0};
    std::atomic<unsigned> whammyDepth{0}, whammyMoves{0};
    std::atomic<unsigned> reports{0};
    std::atomic<unsigned> gameFocuses{0};
    std::atomic<unsigned> gameReports{0};
    std::atomic<unsigned> rejectedBatches{0};
};

void CALLBACK deviceChanged(GameInputCallbackToken, void* context, IGameInputDevice* device,
                            uint64_t, GameInputDeviceStatus state, GameInputDeviceStatus) {
    const auto* info = device->GetDeviceInfo();
    if (info->vendorId != 0x0e6f || info->productId != 0x0248) return;
    auto& mapper = *static_cast<Mapper*>(context);
    std::lock_guard<std::mutex> guard(mapper.deviceLock);
    if (state & GameInputDeviceConnected) mapper.guitar = device;
    else if (mapper.guitar.Get() == device) mapper.guitar.Reset();
}

class ForegroundGame {
public:
    explicit ForegroundGame(const std::wstring& path) : gamePath(path),
        gameDir(path.substr(0, path.find_last_of(L"\\/") + 1)) {}
    bool active() {
        HWND window = GetForegroundWindow();
        DWORD pid = 0;
        GetWindowThreadProcessId(window, &pid);
        if (pid == lastPid && window == lastWindow) return matches;
        lastPid = pid;
        lastWindow = window;
        matches = false;
        HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, pid);
        if (process) {
            wchar_t path[32768];
            DWORD size = ARRAYSIZE(path);
            if (QueryFullProcessImageNameW(process, 0, path, &size))
                matches = CompareStringOrdinal(path, size, gamePath.c_str(), -1, TRUE) == CSTR_EQUAL;
            CloseHandle(process);
        }
        return matches;
    }
    bool receivesMouse() const {
        GUITHREADINFO info{};
        info.cbSize = sizeof(info);
        HWND target = nullptr;
        if (GetGUIThreadInfo(0, &info)) target = info.hwndCapture;
        if (!target) {
            POINT pointer{};
            if (GetCursorPos(&pointer)) target = WindowFromPoint(pointer);
        }
        DWORD pid = 0;
        GetWindowThreadProcessId(target, &pid);
        return matches && pid == lastPid;
    }
    bool usesNativeGuitar() {
        const auto now = GetTickCount64();
        if (nativePid == lastPid && (nativeTilt || now < nextCheck)) return nativeGuitar;
        if (nativePid != lastPid) {
            nativePid = lastPid;
            nativeGuitar = nativeTilt = false;
        }
        nextCheck = now + 1000;
        // Installing the adapter while GH3 is open takes effect at the next launch.
        // Check the library actually in use before retiring keyboard/mouse input.
        HANDLE modules = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, lastPid);
        if (modules == INVALID_HANDLE_VALUE) return nativeGuitar;
        MODULEENTRY32W module{};
        module.dwSize = sizeof(module);
        const auto adapterPath = gameDir + L"xinput1_3.dll";
        const auto backendPath = gameDir + L"RiffmasterXInputBackend.dll";
        if (!Module32FirstW(modules, &module)) {
            CloseHandle(modules);
            return nativeGuitar;
        }
        bool adapterLoaded = false, backendLoaded = false;
        do {
            if (_wcsicmp(module.szExePath, backendPath.c_str()) == 0) backendLoaded = true;
            if (_wcsicmp(module.szExePath, adapterPath.c_str()) == 0) adapterLoaded = true;
        } while (Module32NextW(modules, &module));
        CloseHandle(modules);
        nativeGuitar = adapterLoaded && GetPrivateProfileIntW(L"overrides", L"force_gh_guitar", 0,
                                         (gameDir + L"input_config.ini").c_str()) != 0;
        nativeTilt = backendLoaded && nativeGuitar;
        return nativeGuitar;
    }
    bool usesNativeTilt() const { return nativeTilt; }
    int inwardDirection() const {
        POINT point{};
        RECT client{};
        if (GetCursorPos(&point) && ScreenToClient(lastWindow, &point) && GetClientRect(lastWindow, &client)
                && point.x > client.right / 2) return -1;
        return 1;
    }
private:
    const std::wstring& gamePath;
    const std::wstring gameDir;
    DWORD nativePid = 0;
    bool nativeTilt = false, nativeGuitar = false;
    ULONGLONG nextCheck = 0;
    DWORD lastPid = 0;
    HWND lastWindow = nullptr;
    bool matches = false;
};

struct GameControls {
    Keys held = 0;
    unsigned apply(Keys wanted, Mapper& mapper, ForegroundGame& game) {
        if (wanted & ~held && !game.active()) wanted = 0;
        if ((wanted & ~held & bit(Power)) && !game.receivesMouse()) wanted &= ~bit(Power);
        INPUT events[KeyCount]{};
        Keys changes[KeyCount]{};
        UINT count = 0;
        // Release old notes first, then press frets before strums.
        for (unsigned down = 0; down < 2; ++down) {
            for (int i = 0; i < KeyCount; ++i) {
                const Keys mask = bit(static_cast<Key>(i));
                if (!((held ^ wanted) & mask) || bool(wanted & mask) != bool(down)) continue;
                events[count] = makeInput(static_cast<Key>(i), down != 0);
                changes[count++] = mask;
            }
        }
        if (!count) return 0;
        const UINT sent = SendInput(count, events, sizeof(INPUT));
        unsigned downs = 0;
        for (UINT i = 0; i < sent; ++i) {
            held ^= changes[i];
            if (held & changes[i]) {
                ++downs;
                if (changes[i] == bit(Power)) ++mapper.powerPresses;
            }
        }
        if (sent != count) {
            mapper.status = Status::Blocked;
            ++mapper.rejectedBatches;
        }
        return downs;
    }
};

bool getControls(IGameInputReading* reading, Keys previous, Keys& result, unsigned& whammy) {
    ComPtr<IGameInputRawDeviceReport> report;
    if (!reading->GetRawReport(&report)) return false;
    std::uint8_t bytes[64]{};
    const size_t count = report->GetRawData(sizeof(bytes), bytes);
    if (count < 7) return false;
    result = decode(bytes, count, previous);
    whammy = bytes[3];
    return true;
}

void run(Mapper& mapper) {
    const HRESULT com = CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    const bool fastTimer = timeBeginPeriod(1) == TIMERR_NOERROR;
    ForegroundGame game(mapper.gamePath);
    ComPtr<IGameInputDevice> current;
    ComPtr<IGameInputReading> cursor;
    GameControls output;
    WhammyMotion motion;
    unsigned depth = 0;
    auto songEvent = [&](WPARAM event, Keys down = 0, std::uint64_t timestamp = 0) {
        HWND lyrics = FindWindowW(nullptr, L"GH3 Singalong input");
        if (!lyrics) return;
        PostMessageW(lyrics, WM_APP + 74, event, static_cast<LPARAM>(GetTickCount()));
        if (down) {
            const auto latest = mapper.api->GetCurrentTimestamp();
            const auto age = timestamp < latest ? latest - timestamp : 0;
            LARGE_INTEGER now{}, frequency{};
            QueryPerformanceCounter(&now);
            QueryPerformanceFrequency(&frequency);
            const auto at = static_cast<std::int64_t>(now.QuadPart * 10000000.0 / frequency.QuadPart)
                - static_cast<std::int64_t>(std::min<std::uint64_t>(age, 1000000)) * 10;
            const auto strum = event | ((down & bit(PickUp)) ? 32 : 64);
            PostMessageW(lyrics, WM_APP + 75, strum, static_cast<LPARAM>(at));
        }
    };
    Keys physical = 0, suppress = 0;
    bool wasFocused = false;
    GamePresses presses;
    auto releaseKeys = [&] {
        output.apply(0, mapper, game);
        motion = {};
        presses = {};
    };
    while (!mapper.stop) {
        ComPtr<IGameInputDevice> device;
        {
            std::lock_guard<std::mutex> guard(mapper.deviceLock);
            device = mapper.guitar;
        }
        bool focused = game.active();
        const bool native = focused && game.usesNativeGuitar();
        if (device.Get() != current.Get()) {
            if (current) songEvent(32);
            releaseKeys();
            cursor.Reset();
            current = device;
            physical = suppress = 0;
        }
        if (!focused || !device) releaseKeys();
        if (focused != wasFocused) {
            if (!focused) songEvent(32);
            if (focused) ++mapper.gameFocuses;
            suppress = physical;
            cursor.Reset(); // Do not replay history from the previous foreground app.
        }
        wasFocused = focused;
        if (!device) {
            mapper.status = Status::Waiting;
            Sleep(16);
            continue;
        }
        if (!focused) mapper.status = Status::Background;
        else if (native) mapper.status = Status::Native;
        else if (mapper.status != Status::Blocked) mapper.status = Status::Ready;

        auto apply = [&] {
            if (!focused) return;
            const Keys wanted = game.usesNativeTilt() ? 0 :
                presses.output(physical & ~suppress, GetTickCount64(), native);
            mapper.presses += output.apply(wanted, mapper, game);
        };
        // Walk the input history so even a strum between two polls is preserved.
        // On focus changes, device reconnection or expired history, use the latest state.
        for (int i = 0; i < 64; ++i) {
            ComPtr<IGameInputReading> reading;
            if (!cursor || FAILED(mapper.api->GetNextReading(cursor.Get(), GameInputKindRawDeviceReport,
                                                            device.Get(), &reading))) {
                if (FAILED(mapper.api->GetCurrentReading(GameInputKindRawDeviceReport, device.Get(), &reading))) {
                    releaseKeys();
                    cursor.Reset();
                    physical = suppress = 0;
                    break;
                }
                if (cursor && reading->GetTimestamp() <= cursor->GetTimestamp()) {
                    Keys latest = 0;
                    unsigned latestDepth = 0;
                    if (!getControls(reading.Get(), physical, latest, latestDepth)
                        || (latest == physical && latestDepth == depth)) break;
                }
            }
            const bool baseline = !cursor;
            cursor = reading;
            Keys keys = 0;
            if (!getControls(reading.Get(), physical, keys, depth)) continue;
            mapper.whammyDepth = depth;
            ++mapper.reports;
            if (focused) ++mapper.gameReports;
            if (baseline) suppress |= keys;
            suppress &= keys;
            const Keys down = keys & ~physical & ~suppress;
            physical = keys;
            if (focused) {
                if (down & (bit(Back) | bit(Start))) songEvent(32);
                if (down & (bit(PickUp) | bit(PickDown))) songEvent(keys & 31, down, reading->GetTimestamp());
                presses.press(down, GetTickCount64());
                apply();
            }
        }
        apply();
        if (focused && !native && cursor) {
            const auto now = GetTickCount64();
            const int step = motion.movement(depth, now);
            if (step) {
                if (game.active() && game.receivesMouse()) {
                    if (!motion.offset) motion.direction = game.inwardDirection();
                    INPUT event{};
                    event.type = INPUT_MOUSE;
                    event.mi.dx = step * motion.direction;
                    event.mi.dwFlags = MOUSEEVENTF_MOVE | MOUSEEVENTF_MOVE_NOCOALESCE;
                    if (SendInput(1, &event, sizeof(event)) == 1) {
                        motion.accept(step, depth, now);
                        ++mapper.whammyMoves;
                    } else ++mapper.rejectedBatches;
                } else motion = {};
            }
        }
        Sleep(focused ? 2 : 12);
    }
    releaseKeys();
    if (fastTimer) timeEndPeriod(1);
    if (SUCCEEDED(com)) CoUninitialize();
}

HWND statusLabel;
LRESULT CALLBACK windowProc(HWND window, UINT message, WPARAM wp, LPARAM lp) {
    auto* mapper = reinterpret_cast<Mapper*>(GetWindowLongPtrW(window, GWLP_USERDATA));
    switch (message) {
    case WM_NCCREATE:
        SetWindowLongPtrW(window, GWLP_USERDATA, reinterpret_cast<LONG_PTR>(
            reinterpret_cast<CREATESTRUCTW*>(lp)->lpCreateParams));
        break;
    case WM_CREATE: {
        const auto instance = reinterpret_cast<CREATESTRUCTW*>(lp)->hInstance;
        auto control = [&](const wchar_t* cls, const wchar_t* text, DWORD style, int x, int y, int w, int h, int id) {
            HWND child = CreateWindowW(cls, text, WS_VISIBLE | WS_CHILD | style, x, y, w, h, window,
                reinterpret_cast<HMENU>(static_cast<INT_PTR>(id)), instance, nullptr);
            SendMessageW(child, WM_SETFONT, reinterpret_cast<WPARAM>(GetStockObject(DEFAULT_GUI_FONT)), TRUE);
            return child;
        };
        statusLabel = control(L"STATIC", L"Waiting for the guitar...", 0, 18, 15, 420, 34, 0);
        control(L"STATIC", L"The three-line Menu button is Start. Strum to move and press green to select.\r\n"
            L"View goes back or pauses. Play using either fret bank.\r\n"
            L"Tilt for Star Power (middle mouse). Press the whammy bar for whammy.", 0, 18, 53, 438, 74, 0);
        control(L"BUTTON", L"Stop mapper", WS_TABSTOP, 18, 134, 104, 28, 1);
        SetTimer(window, 1, 300, nullptr);
        return 0;
    }
    case WM_TIMER:
        if (mapper) {
            const wchar_t* state = L"Waiting for Riffmaster";
            switch (mapper->status.load()) {
            case Status::Background: state = L"Guitar connected. Switch to GH3 to play."; break;
            case Status::Ready: state = L"Active in Guitar Hero III"; break;
            case Status::Native: state = L"GH3 is using native guitar input"; break;
            case Status::Blocked: state = L"Windows blocked input. Use the same privilege level as GH3."; break;
            default: break;
            }
            std::wstring counts = L"Game key presses: " + std::to_wstring(mapper->presses.load())
                + L"   Guitar reports: " + std::to_wstring(mapper->reports.load())
                + L"   Star Power clicks: " + std::to_wstring(mapper->powerPresses.load());
            SetWindowTextW(statusLabel, (std::wstring(state) + L"\r\n" + counts).c_str());
            const auto details = L" | Game sessions: " + std::to_wstring(mapper->gameFocuses.load())
                + L"   Whammy: " + std::to_wstring((mapper->whammyDepth.load() * 100 + 127) / 255)
                + L"%   Whammy moves: " + std::to_wstring(mapper->whammyMoves.load())
                + L"   In-game reports: " + std::to_wstring(mapper->gameReports.load())
                + L"   Rejected: " + std::to_wstring(mapper->rejectedBatches.load());
            SetWindowTextW(window, (std::wstring(title) + L" | " + state + L" | " + counts + details).c_str());
        }
        return 0;
    case WM_COMMAND:
        if (LOWORD(wp) == 1) DestroyWindow(window);
        return 0;
    case WM_DESTROY: PostQuitMessage(0); return 0;
    }
    return DefWindowProcW(window, message, wp, lp);
}

void startLyrics(const std::wstring& gamePath) {
    if (FindWindowW(nullptr, L"GH3 Singalong input")) return;
    wchar_t self[32768];
    DWORD size = GetModuleFileNameW(nullptr, self, ARRAYSIZE(self));
    if (!size || size == ARRAYSIZE(self)) return;
    std::wstring path(self, size);
    path.resize(path.find_last_of(L"\\/") + 1);
    path += L"GH3Lyrics.exe";
    if (GetFileAttributesW(path.c_str()) == INVALID_FILE_ATTRIBUTES) return;
    std::wstring command = L"\"" + path + L"\" \"" + gamePath + L"\"";
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    PROCESS_INFORMATION process{};
    if (CreateProcessW(path.c_str(), command.data(), nullptr, nullptr, FALSE, 0, nullptr, nullptr,
            &startup, &process)) {
        CloseHandle(process.hThread);
        CloseHandle(process.hProcess);
    }
}

int WINAPI wWinMain(HINSTANCE instance, HINSTANCE, PWSTR, int) {
    HANDLE single = CreateMutexW(nullptr, FALSE, L"Local\\GH3.Riffmaster.Mapper");
    if (!single || GetLastError() == ERROR_ALREADY_EXISTS) {
        if (HWND existing = FindWindowW(L"GH3RiffmasterMapping", nullptr)) {
            ShowWindow(existing, SW_RESTORE);
            SetForegroundWindow(existing);
        }
        if (single) CloseHandle(single);
        return 0;
    }
    Mapper mapper;
    wchar_t path[32768]; DWORD size = ARRAYSIZE(path);
    if (MsiGetComponentPathW(L"{0CE1A6C0-F3F7-49E6-8F9D-2431F9827441}",
            L"{1556E364-C12E-4705-AD7B-9AF902867449}", path, &size) != INSTALLSTATE_LOCAL) {
        MessageBoxW(nullptr, L"Windows Installer could not locate the installed Guitar Hero III executable.", title, MB_ICONERROR);
        return 1;
    }
    mapper.gamePath = path;
    CoInitializeEx(nullptr, COINIT_MULTITHREADED);
    // Use the Windows entry point so the mapper's per-executable runtime choice is honored.
    auto dll = LoadLibraryExW(L"GameInput.dll", nullptr, LOAD_LIBRARY_SEARCH_SYSTEM32);
    using Create = decltype(&GameInputCreate);
    auto create = dll ? reinterpret_cast<Create>(GetProcAddress(dll, "GameInputCreate")) : nullptr;
    if (!create || FAILED(create(mapper.api.GetAddressOf()))) {
        MessageBoxW(nullptr, L"Windows GameInput could not start.", title, MB_ICONERROR);
        return 1;
    }
    GameInputCallbackToken token{};
    // The in-box v0 runtime permits background controller input under its default policy.
    mapper.api->SetFocusPolicy(GameInputDefaultFocusPolicy);
    if (FAILED(mapper.api->RegisterDeviceCallback(nullptr, GameInputKindRawDeviceReport,
            GameInputDeviceConnected, GameInputBlockingEnumeration, &mapper, deviceChanged, &token))) {
        MessageBoxW(nullptr, L"Windows could not register the Riffmaster input listener.", title, MB_ICONERROR);
        return 1;
    }
    WNDCLASSW wc{};
    wc.lpfnWndProc = windowProc;
    wc.hInstance = instance;
    wc.hCursor = LoadCursor(nullptr, IDC_ARROW);
    wc.hbrBackground = reinterpret_cast<HBRUSH>(COLOR_WINDOW + 1);
    wc.lpszClassName = L"GH3RiffmasterMapping";
    RegisterClassW(&wc);
    HWND window = CreateWindowW(wc.lpszClassName, title, WS_OVERLAPPED | WS_CAPTION | WS_SYSMENU | WS_MINIMIZEBOX,
        CW_USEDEFAULT, CW_USEDEFAULT, 478, 219, nullptr, nullptr, instance, &mapper);
    if (!window) return 1;
    ShowWindow(window, SW_SHOWMINNOACTIVE);
    startLyrics(mapper.gamePath);
    std::thread worker(run, std::ref(mapper));
    MSG msg{};
    while (GetMessageW(&msg, nullptr, 0, 0) > 0) {
        TranslateMessage(&msg);
        DispatchMessageW(&msg);
    }
    mapper.stop = true;
    worker.join();
    mapper.api->UnregisterCallback(token, UINT64_MAX);
    mapper.guitar.Reset();
    mapper.api.Reset();
    FreeLibrary(dll);
    CoUninitialize();
    CloseHandle(single);
    return 0;
}
