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

// GH3's mouse binding needs a distinct lateral stroke. Make even the first
// stroke large enough to register, then scale total mouse travel per second
// linearly with the reported depth. Alternate between the origin and one
// point inside the game window so the pointer doesn't walk across the screen.
struct WhammyMotion {
    int offset = 0;
    std::uint64_t lastStroke = 0;
    bool armed = false;
    bool moving = false;
    static constexpr unsigned rest = 2;
    int movement(unsigned depth, std::uint64_t now) const {
        if (depth <= rest) return -offset;
        if (!armed) return 0;
        const unsigned active = depth - rest;
        constexpr unsigned range = 255 - rest;
        // The former full stroke was 62 mouse counts. Keep that known-working
        // size at the bottom of the range, reaching 96 at a full press.
        const int width = 62 + static_cast<int>(34 * active / range);
        const int step = offset ? -offset : width;
        const unsigned distance = static_cast<unsigned>(step < 0 ? -step : step);
        // 96 counts every 32 ms at full depth. Recompute the interval on
        // every poll so pushing deeper responds even after a shallow press.
        const unsigned rate = 3 * active;
        const unsigned interval = (distance * range + rate - 1) / rate;
        return !moving || now - lastStroke >= interval ? step : 0;
    }
    void accept(int delta, unsigned depth, std::uint64_t now) {
        offset += delta;
        if (depth <= rest) { armed = true; moving = false; }
        else if (delta) { lastStroke = now; moving = true; }
    }
};
}
