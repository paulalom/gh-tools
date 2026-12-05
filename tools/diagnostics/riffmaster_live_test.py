import ctypes as c
import time
import tkinter as tk
import uuid

from check_riffmaster import callback_type, method, out, ptr, release, u64, uint


window = tk.Tk()
window.title("Riffmaster input test")
left = max(0, (window.winfo_screenwidth() - 540) // 2)
top = max(0, (window.winfo_screenheight() - 230) // 2)
window.geometry(f"540x230+{left}+{top}")
window.attributes("-topmost", True)
title = tk.Label(window, text="Hold green and strum down, then up.", font=("Segoe UI", 17))
title.pack(pady=(16, 4))
tk.Label(window, text="Release green and tap red. Keep this window selected.").pack()
status = tk.StringVar(value="Waiting for the Xbox Riffmaster")
tk.Label(window, textvariable=status, font=("Segoe UI", 12)).pack(pady=16)
summary = tk.StringVar(value="Detected so far: none")
tk.Label(window, textvariable=summary, wraplength=510).pack()
tk.Button(window, text="Close", command=window.destroy).pack(pady=10)
window.update()
window.lift()
window.after(3500, lambda: window.attributes("-topmost", False))

c.windll.ole32.CoInitializeEx(None, 0)
api = ptr()
iid = (c.c_ubyte * 16).from_buffer_copy(uuid.UUID("11BE2A7E-4254-445A-9C09-FFC40F006918").bytes_le)
hr = c.windll.GameInputRedist.GameInputInitialize(out(iid), out(api))
if hr < 0:
    raise RuntimeError(f"GameInput initialization error {hr & 0xffffffff:#x}")
method(api, 21, None, uint)(api, 0x40)
device = None


@callback_type
def on_device(token, context, candidate, timestamp, current, previous):
    global device
    info = method(candidate, 3, ptr)(candidate)
    ids = (c.c_ushort * 2).from_address(info + 4)
    if tuple(ids) == (0x0e6f, 0x0248) and current & 1 and device is None:
        method(candidate, 1, uint)(candidate)
        device = ptr(candidate)


token = u64()
reg = method(api, 9, c.c_long, ptr, uint, uint, uint, ptr, callback_type, c.POINTER(u64))
if reg(api, None, 1, 1, 2, None, on_device, out(token)) < 0:
    raise RuntimeError("Could not subscribe to the guitar")

seen = set()
got_packet = False
last_focus = None
raw_buffer = (c.c_ubyte * 512)()
required = {"green", "red", "strum up", "strum down"}


def poll():
    global got_packet, last_focus
    focused = bool(window.focus_displayof())
    if focused != last_focus:
        print("Test window active:", focused, flush=True)
        last_focus = focused
    active = set()
    if device:
        reading = ptr()
        hr = method(api, 4, c.c_long, uint, ptr, c.POINTER(ptr))(api, 1, device, out(reading))
        if hr >= 0:
            report = ptr()
            if method(reading, 7, c.c_bool, c.POINTER(ptr))(reading, out(report)):
                n = method(report, 6, c.c_size_t, c.c_size_t, ptr)(report, len(raw_buffer), raw_buffer)
                if n >= 7:
                    if not got_packet:
                        print("Received physical guitar report, bytes:", n, flush=True)
                    got_packet = True
                    frets = raw_buffer[5] | raw_buffer[6]
                    for index, name in enumerate(("green", "red", "yellow", "blue", "orange")):
                        if frets & (1 << index):
                            active.add(name)
                    if raw_buffer[1] & 1:
                        active.add("strum up")
                    if raw_buffer[1] & 2:
                        active.add("strum down")
                release(report)
            nav = uint()
            if method(reading, 24, c.c_bool, c.POINTER(uint))(reading, out(nav)):
                for mask, name in ((4, "green"), (8, "red"), (16, "strum up"), (32, "strum down")):
                    if nav.value & mask:
                        active.add(name)
            release(reading)
        status.set("Pressed: " + ", ".join(sorted(active)) if active else "Connected. Waiting for a button or strum.")
    if active - seen:
        seen.update(active)
        print("Detected:", ", ".join(sorted(seen)), flush=True)
        summary.set("Detected so far: " + ", ".join(sorted(seen)))
        if required <= seen:
            summary.set("Confirmed: green, red, strum up and strum down.")
    window.after(8, poll)


try:
    window.after(0, poll)
    print("Input test window open", flush=True)
    window.mainloop()
finally:
    method(api, 13, c.c_bool, u64, u64)(api, token, 1_000_000)
    if device:
        release(device)
    release(api)
    print("Final detections:", ", ".join(sorted(seen)) or "none", flush=True)
