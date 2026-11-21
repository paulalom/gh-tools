#pragma once
#include <windows.h>
#include "controls.h"

namespace gh3 {
inline INPUT makeInput(Key key, bool down) {
    INPUT event{};
    if (key == Power) {
        event.type = INPUT_MOUSE;
        event.mi.dwFlags = down ? MOUSEEVENTF_MIDDLEDOWN : MOUSEEVENTF_MIDDLEUP;
        return event;
    }
    // GH3 keyboard scan codes. Bit 8 marks E0, and Power uses the mouse path above.
    constexpr std::array<unsigned, KeyCount> scans{
        0x2f, 0x2e, 0x2d, 0x2c, 0x2a, 0x36, 0x35, 0x148, 0x150,
        0x14b, 0x14d, 0x1c, 0x01, 0, 0x138, 0x0e
    };
    event.type = INPUT_KEYBOARD;
    event.ki.wScan = static_cast<WORD>(scans[key] & 0xff);
    event.ki.dwFlags = KEYEVENTF_SCANCODE | (down ? 0 : KEYEVENTF_KEYUP)
        | ((scans[key] & 0x100) ? KEYEVENTF_EXTENDEDKEY : 0);
    return event;
}
}
