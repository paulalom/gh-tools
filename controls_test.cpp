#include "controls.h"
#include "input_event.h"
#include <cassert>

using namespace gh3;
int main() {
    std::array<std::uint8_t, 32> packet{};
    auto read = [&](Keys previous = 0) { return decode(packet.data(), packet.size(), previous); };
    assert(read() == 0);
    packet[5] = 0x05;
    packet[6] = 0x12;
    packet[1] = 0x40;
    assert(read() == (bit(Green) | bit(Confirm) | bit(Yellow) | bit(Red) | bit(Orange)));
    packet[1] = 1;
    assert((read() & (bit(PickUp) | bit(MenuUp))) == (bit(PickUp) | bit(MenuUp)));
    packet[1] = 2;
    assert((read() & (bit(PickDown) | bit(MenuDown))) == (bit(PickDown) | bit(MenuDown)));
    assert(!(read() & (bit(PickUp) | bit(MenuUp))));
    packet.fill(0);
    packet[0] = 0x04;
    assert(read() == bit(Start));
    packet[0] = 0x08;
    packet[1] = 0x4c;
    assert(read() == (bit(Back) | bit(MenuLeft) | bit(MenuRight)));
    packet[0] = 0;
    packet[1] = 0x40;
    assert(read() == 0);
    packet[6] = 1;
    assert(read() == (bit(Green) | bit(Confirm)));
    packet.fill(0);
    packet[2] = 0xe0;
    packet[3] = 90;
    const auto both = bit(Power);
    assert(read() == both);
    packet[2] = tiltTrigger - 1;
    packet[3] = 11;
    assert(read() == 0 && read(both) == both);
    packet[2] = 0x10;
    packet[3] = 1;
    assert(read(both) == 0);
    assert(decode(packet.data(), 4, both) == 0);
    WhammyMotion motion;
    assert(motion.movement(240, 0) == 0);
    motion.accept(0, 0, 0);
    assert(motion.movement(2, 0) == 0);
    const int shallow = motion.movement(30, 1);
    assert(shallow >= 62 && motion.movement(3, 1) >= 62);
    motion.accept(-shallow, 30, 1); // Pointer started on the right.
    assert(motion.movement(30, 40) == 0);
    assert(motion.movement(255, 40) == shallow); // Deeper press takes effect immediately.
    motion.accept(shallow, 255, 40);
    assert(motion.movement(255, 71) == 0 && motion.movement(255, 72) == 96);
    motion.accept(96, 255, 72);
    assert(motion.movement(0, 73) == -96);
    motion.accept(-96, 0, 73);
    assert(motion.offset == 0 && motion.movement(0, 1000) == 0);

    // Actual intermediate readings from a physical sweep. Across a hold, total
    // mouse travel should follow the sensor, including below its first quarter.
    for (unsigned depth : {10u, 30u, 64u, 115u, 154u, 192u, 255u}) {
        WhammyMotion held;
        held.accept(0, 0, 0);
        unsigned travel = 0;
        constexpr unsigned elapsed = 16000;
        for (unsigned ms = 0; ms < elapsed; ms += 2) {
            const int step = held.movement(depth, ms);
            if (!step) continue;
            const unsigned distance = static_cast<unsigned>(step < 0 ? -step : step);
            assert(distance >= 62 && distance <= 96);
            travel += distance;
            held.accept(step, depth, ms);
            assert(held.offset >= 0 && held.offset <= 96);
        }
        const unsigned expected = elapsed * 3 * (depth - WhammyMotion::rest) / (255 - WhammyMotion::rest);
        assert(travel >= expected * 94 / 100 && travel <= expected + 96);
    }
    const INPUT lift = makeInput(Power, true), lower = makeInput(Power, false);
    assert(lift.type == INPUT_MOUSE && lift.mi.dwFlags == MOUSEEVENTF_MIDDLEDOWN);
    assert(lower.type == INPUT_MOUSE && lower.mi.dwFlags == MOUSEEVENTF_MIDDLEUP);
    const INPUT fret = makeInput(Green, true), arrowUp = makeInput(MenuUp, false);
    assert(fret.type == INPUT_KEYBOARD && fret.ki.wScan == 0x2f && fret.ki.dwFlags == KEYEVENTF_SCANCODE);
    assert(arrowUp.type == INPUT_KEYBOARD && arrowUp.ki.wScan == 0x48);
    assert(arrowUp.ki.dwFlags == (KEYEVENTF_SCANCODE | KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP));
    packet.fill(0);
    const std::array<unsigned, 10> tiltReadings{93, 127, 159, 160, 182, 155, 132, 131, 155, 160};
    const std::array<bool, 10> expectedPower{false, false, false, true, true, true, true, false, false, true};
    Keys previous = 0;
    for (std::size_t i = 0; i < tiltReadings.size(); ++i) {
        packet[2] = static_cast<std::uint8_t>(tiltReadings[i]);
        previous = read(previous);
        assert(previous == (expectedPower[i] ? bit(Power) : 0));
    }
}
