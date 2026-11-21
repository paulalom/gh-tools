#pragma once
#include <array>
#include <cstddef>
#include <cstdint>

namespace gh3 {
enum Key {
    Green, Red, Yellow, Blue, Orange, PickUp, PickDown, MenuUp, MenuDown,
    MenuLeft, MenuRight, Confirm, Back, Power, Start, KeyCount
};
using Keys = std::uint32_t;
constexpr Keys bit(Key key) { return Keys{1} << key; }

// Separate lift and release levels keep a raised neck from firing repeatedly.
constexpr std::uint8_t tiltTrigger = 160;
constexpr std::uint8_t tiltRelease = 132;

inline Keys decode(const std::uint8_t* raw, std::size_t size, Keys previous) {
    if (size < 7) return 0;
    Keys keys = (raw[5] | raw[6]) & 0x1f; // Main and solo fret banks.
    if (keys & bit(Green)) keys |= bit(Confirm);
    if (raw[1] & 1) keys |= bit(PickUp) | bit(MenuUp);
    if (raw[1] & 2) keys |= bit(PickDown) | bit(MenuDown);
    if (raw[1] & 4) keys |= bit(MenuLeft);
    if (raw[1] & 8) keys |= bit(MenuRight);
    if (raw[0] & 4) keys |= bit(Start);   // Three-line Menu button
    if (raw[0] & 8) keys |= bit(Back);    // View
    if (raw[2] >= ((previous & bit(Power)) ? tiltRelease : tiltTrigger)) keys |= bit(Power);
    return keys;
}

// GH3's keyboard/mouse mode reads side-to-side motion. Alternate around the
// starting point while held, so a partial bend continues between input reports.
struct WhammyMotion {
    int offset = 0;
    bool right = true;
    std::uint64_t next = 0;
    bool armed = false;
    int movement(unsigned depth, std::uint64_t now) const {
        if (depth <= 3) return -offset;
        if (!armed || now < next) return 0;
        const int amplitude = 1 + static_cast<int>((depth - 4) * 30 / 251);
        return (right ? amplitude : -amplitude) - offset;
    }
    void accept(int delta, unsigned depth, std::uint64_t now) {
        offset += delta;
        if (depth <= 3) { right = true; next = 0; armed = true; }
        else if (delta) { right = !right; next = now + 32; }
    }
};
}
