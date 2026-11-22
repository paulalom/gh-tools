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

// Give each bar position a mouse offset. A held position generates no motion.
struct WhammyMotion {
    unsigned sentDepth = 0;
    std::uint64_t lastMove = 0;
    bool armed = false;
    int direction = 1;
    static constexpr unsigned rest = 4, start = 9, jitter = 4;
    static int position(unsigned depth) {
        // Keep the initial shallow stroke detectable by GH3's mouse binding.
        // The rest of the travel adds to that offset in a straight line.
        return depth <= rest ? 0 : 62 + static_cast<int>((depth - rest) / 2);
    }
    int movement(unsigned depth, std::uint64_t now) {
        if (depth <= rest) {
            armed = true;
            return -position(sentDepth);
        }
        if (!armed || (!sentDepth && depth < start)) return 0;
        const unsigned change = depth > sentDepth ? depth - sentDepth : sentDepth - depth;
        if (change <= jitter || (sentDepth && now - lastMove < 32)) return 0;
        return position(depth) - position(sentDepth);
    }
    void accept(unsigned depth, std::uint64_t now) {
        sentDepth = depth <= rest ? 0 : depth;
        lastMove = now;
    }
};
}
