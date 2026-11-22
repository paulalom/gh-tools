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
    assert(motion.movement(0, 0) == 0);
    assert(motion.movement(7, 0) == 0);
    const int shallow = motion.movement(30, 1);
    assert(shallow >= 62 && motion.movement(30, 2) == shallow); // Retry an unsent stroke.
    motion.accept(shallow, 30, 2);
    assert(motion.movement(37, 15) == 0);
    assert(motion.movement(30, 60) == 0); // Brief excursion returned before the next sample.
    int travel = shallow;
    unsigned now = 100;
    for (unsigned depth : {30u, 37u, 44u, 37u, 30u, 115u, 122u, 115u, 154u, 255u, 154u, 115u, 30u}) {
        const int step = motion.movement(depth, now);
        if (depth != motion.sentDepth) {
            assert(step >= 62 || step <= -62);
            travel += step;
            motion.accept(step, depth, now);
        }
        assert(travel == motion.offset && travel >= 0 && travel <= 96);
        // Even with sensor noise, thousands of polls on a held note stay quiet.
        for (unsigned i = 0; i < 2000; ++i) {
            const unsigned noisy = depth - i % 4;
            assert(motion.movement(noisy, now + 2 * i) == 0);
        }
        now += 4000;
    }
    assert(motion.movement(0, now) == -travel);
    motion.accept(-travel, 0, now);
    assert(motion.movement(0, now + 1000) == 0);
    const int initial = motion.movement(WhammyMotion::start, now + 1000);
    assert(initial >= 62);
    motion.accept(initial, WhammyMotion::start, now + 1000);
    assert(motion.movement(0, now + 1001) == -initial);
    const int backToOrigin = motion.movement(20, now + 1100);
    assert(backToOrigin == -initial);
    motion.accept(backToOrigin, 20, now + 1100);
    assert(motion.movement(0, now + 1200) == 0);
    assert(motion.movement(20, now + 1300) >= 62); // A release at the origin rearms the next press.
    const INPUT lift = makeInput(Power, true), lower = makeInput(Power, false);
    assert(lift.type == INPUT_MOUSE && lift.mi.dwFlags == MOUSEEVENTF_MIDDLEDOWN);
    assert(lower.type == INPUT_MOUSE && lower.mi.dwFlags == MOUSEEVENTF_MIDDLEUP);
    const INPUT fret = makeInput(Green, true), arrowUp = makeInput(MenuUp, false);
    assert(fret.type == INPUT_KEYBOARD && fret.ki.wScan == 0x2f && fret.ki.dwFlags == KEYEVENTF_SCANCODE);
    assert(arrowUp.type == INPUT_KEYBOARD && arrowUp.ki.wScan == 0x48);
    assert(arrowUp.ki.dwFlags == (KEYEVENTF_SCANCODE | KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP));
    packet.fill(0);
    // A normal playing angle and small movements stay below the trigger.
    // Shorter lifts fire once and rearm after the neck is lowered.
    const std::array<unsigned, 10> tiltReadings{93, 110, 131, 132, 146, 127, 120, 119, 128, 134};
    const std::array<bool, 10> expectedPower{false, false, false, true, true, true, true, false, false, true};
    Keys previous = 0;
    for (std::size_t i = 0; i < tiltReadings.size(); ++i) {
        packet[2] = static_cast<std::uint8_t>(tiltReadings[i]);
        previous = read(previous);
        assert(previous == (expectedPower[i] ? bit(Power) : 0));
    }
    GamePresses presses;
    const Keys played = bit(Green) | bit(Confirm) | bit(PickUp) | bit(MenuUp);
    presses.press(played | bit(Power), 100);
    assert(presses.output(played | bit(Power), 100, true) == bit(Power));
    assert(presses.output(0, 110, false) == (bit(PickUp) | bit(MenuUp) | bit(Power)));
    assert(presses.output(0, 189, true) == bit(Power));
    assert(presses.output(played | bit(Start), 190, true) == 0);
    assert(presses.output(played, 190, false) == played);
    presses = {};
    // Replay two neck lifts while fretting. Count middle-button down transitions.
    previous = 0;
    Keys sent = 0;
    unsigned clicks = 0;
    for (std::size_t i = 0; i < tiltReadings.size(); ++i) {
        packet[2] = static_cast<std::uint8_t>(tiltReadings[i]);
        const Keys physical = read(previous) | played;
        const auto sampleTime = 1000 + i * 40;
        presses.press(physical & ~previous, sampleTime);
        const Keys wanted = presses.output(physical, sampleTime, true);
        assert((wanted & ~bit(Power)) == 0);
        if (wanted & ~sent) ++clicks;
        previous = physical;
        sent = wanted;
    }
    assert(clicks == 2);
}
