#pragma once
#include <array>
#include <cstddef>
#include <cstdint>

namespace gh3 {
enum Key {
    Green, Red, Yellow, Blue, Orange, PickUp, PickDown, MenuUp, MenuDown,
    MenuLeft, MenuRight, Confirm, Back, Power, Whammy, Start, KeyCount
};
using Keys = std::uint32_t;
constexpr Keys bit(Key key) { return Keys{1} << key; }

// Set 1 scan codes from the PC game's keyboard diagram. 0x100 marks E0.
constexpr std::array<unsigned, KeyCount> scans{
    0x2f, 0x2e, 0x2d, 0x2c, 0x2a, 0x36, 0x35, 0x148, 0x150,
    0x14b, 0x14d, 0x1c, 0x01, 0x39, 0x138, 0x0e
};

inline Keys decode(const std::uint8_t* raw, std::size_t size, Keys previous) {
    if (size < 7) return 0;
    Keys keys = (raw[5] | raw[6]) & 0x1f; // Main and solo fret banks.
    if (raw[1] & 1) keys |= bit(PickUp) | bit(MenuUp);
    if (raw[1] & 2) keys |= bit(PickDown) | bit(MenuDown);
    if (raw[1] & 4) keys |= bit(MenuLeft);
    if (raw[1] & 8) keys |= bit(MenuRight);
    if (raw[0] & 4) keys |= bit(Confirm); // Menu
    if (raw[0] & 8) keys |= bit(Back);    // View
    // Solo frets share the neck-stick click flag on this controller.
    if ((raw[1] & 0x40) && !(raw[6] & 0x1f)) keys |= bit(Start);
    if (raw[2] >= ((previous & bit(Power)) ? 0xa0 : 0xd0)) keys |= bit(Power);
    if (raw[3] >= ((previous & bit(Whammy)) ? 8 : 20)) keys |= bit(Whammy);
    return keys;
}
}
