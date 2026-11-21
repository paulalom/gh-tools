#include "controls.h"
#include <cassert>

using namespace gh3;
int main() {
    std::array<std::uint8_t, 32> packet{};
    auto read = [&](Keys previous = 0) { return decode(packet.data(), packet.size(), previous); };
    assert(read() == 0);
    packet[5] = 0x05;
    packet[6] = 0x12;
    packet[1] = 0x40;
    assert(read() == (bit(Green) | bit(Yellow) | bit(Red) | bit(Orange)));
    packet[1] = 1;
    assert((read() & (bit(PickUp) | bit(MenuUp))) == (bit(PickUp) | bit(MenuUp)));
    packet[1] = 2;
    assert((read() & (bit(PickDown) | bit(MenuDown))) == (bit(PickDown) | bit(MenuDown)));
    assert(!(read() & (bit(PickUp) | bit(MenuUp))));
    packet.fill(0);
    packet[0] = 0x0c;
    packet[1] = 0x4c;
    assert(read() == (bit(Confirm) | bit(Back) | bit(MenuLeft) | bit(MenuRight) | bit(Start)));
    packet.fill(0);
    packet[2] = 0xe0;
    packet[3] = 90;
    const auto both = bit(Power) | bit(Whammy);
    assert(read() == both);
    packet[2] = 0xb0;
    packet[3] = 11;
    assert(read() == 0 && read(both) == both);
    packet[2] = 0x10;
    packet[3] = 1;
    assert(read(both) == 0);
    assert(decode(packet.data(), 4, both) == 0);
}
