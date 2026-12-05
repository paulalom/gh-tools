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
constexpr std::uint8_t tiltTrigger = 132;
constexpr std::uint8_t tiltRelease = 120;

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

struct GamePresses {
    std::uint64_t upUntil = 0, downUntil = 0, powerUntil = 0;
    void press(Keys down, std::uint64_t now) {
        if (down & bit(PickUp)) upUntil = now + 24;
        if (down & bit(PickDown)) downUntil = now + 24;
        // Preserve quick lifts that cross both thresholds between game frames.
        if (down & bit(Power)) powerUntil = now + 90;
    }
    Keys output(Keys held, std::uint64_t now, bool native) const {
        if (now < powerUntil) held |= bit(Power);
        // The native adapter handles the strings, strum, menu buttons and whammy.
        // The mapper supplements only the calibrated Star Power gesture.
        if (native) return held & bit(Power);
        if (now < upUntil) held |= bit(PickUp) | bit(MenuUp);
        if (now < downUntil) held |= bit(PickDown) | bit(MenuDown);
        return held;
    }
};

// Legacy mouse mode responds to side-to-side strokes. Each stroke requires
// actual bar movement and is wide enough to register even on a shallow bend.
struct WhammyMotion {
    unsigned sentDepth = 0;
    int offset = 0;
    std::uint64_t lastMove = 0;
    bool armed = false;
    int direction = 1;
    static constexpr unsigned rest = 4, start = 9, jitter = 4;
    int movement(unsigned depth, std::uint64_t now) {
        if (depth <= rest) {
            armed = true;
            if (offset == 0) sentDepth = 0;
            return -offset;
        }
        if (!armed || (!sentDepth && depth < start)) return 0;
        const unsigned change = depth > sentDepth ? depth - sentDepth : sentDepth - depth;
        if (change <= jitter || (sentDepth && now - lastMove < 48)) return 0;
        return offset ? -offset : 62 + static_cast<int>(34 * depth / 255);
    }
    void accept(int step, unsigned depth, std::uint64_t now) {
        offset += step;
        sentDepth = depth <= rest ? 0 : depth;
        lastMove = now;
    }
};
}
