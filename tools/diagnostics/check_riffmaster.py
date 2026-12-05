import ctypes as c
import sys
import time

ptr = c.c_void_p
uint = c.c_uint32
u64 = c.c_uint64
out = c.byref
callback_type = c.WINFUNCTYPE(None, u64, ptr, ptr, u64, uint, uint)


def method(obj, slot, result, *arguments):
    table = c.cast(obj, c.POINTER(c.POINTER(ptr))).contents
    return c.WINFUNCTYPE(result, ptr, *arguments)(table[slot])


def release(obj):
    method(obj, 2, uint)(obj)


def main():
    c.windll.ole32.CoInitializeEx(None, 0)
    api = ptr()
    hr = c.windll.gameinput.GameInputCreate(out(api))
    print(f"GameInput initialization {hr & 0xffffffff:#x}", flush=True)
    if hr < 0:
        return 1
    guitar = None

    @callback_type
    def device_found(token, context, device, timestamp, status, previous):
        nonlocal guitar
        info = method(device, 3, ptr)(device)
        vendor, product = (c.c_ushort * 2).from_address(info + 4)
        if (vendor, product) == (0x0e6f, 0x0248) and status & 1 and not guitar:
            method(device, 1, uint)(device)
            guitar = ptr(device)
            print("Riffmaster available to GameInput", flush=True)

    token = u64()
    register = method(api, 9, c.c_long, ptr, uint, uint, uint, ptr, callback_type, c.POINTER(u64))
    hr = register(api, None, 1, 1, 2, None, device_found, out(token))
    print(f"Device enumeration {hr & 0xffffffff:#x}", flush=True)
    last = None
    last_controls = None
    last_hr = None
    end = time.monotonic() + float(sys.argv[1])
    while time.monotonic() < end:
        if guitar:
            reading = ptr()
            hr = method(api, 4, c.c_long, uint, ptr, c.POINTER(ptr))(api, 1, guitar, out(reading))
            if hr != last_hr:
                print(f"Reading status {hr & 0xffffffff:#x}", flush=True)
                last_hr = hr
            if hr >= 0:
                nav = uint()
                method(reading, 24, c.c_bool, c.POINTER(uint))(reading, out(nav))
                buttons = (c.c_bool * 128)()
                button_count = method(reading, 11, uint, uint, ptr)(reading, len(buttons), buttons)
                controls = (nav.value, tuple(i for i in range(button_count) if buttons[i]))
                if controls != last_controls:
                    print("Navigation and buttons", controls, flush=True)
                    last_controls = controls
                report = ptr()
                if method(reading, 7, c.c_bool, c.POINTER(ptr))(reading, out(report)):
                    size = method(report, 5, c.c_size_t)(report)
                    if 0 < size <= 512:
                        data = c.create_string_buffer(size)
                        count = method(report, 6, c.c_size_t, c.c_size_t, ptr)(report, size, data)
                        raw = data.raw[:count]
                        if raw != last:
                            print("Report", raw.hex(" "), flush=True)
                            last = raw
                    release(report)
                release(reading)
        time.sleep(0.01)
    method(api, 13, c.c_bool, u64, u64)(api, token, 1_000_000)
    if guitar:
        release(guitar)
    release(api)
    return 0


if __name__ == "__main__":
    sys.exit(main())
