"""Read only the Riffmaster. Record GH3 focus and changes to the guitar input."""
import ctypes as c
from ctypes import wintypes as w
import os, time, sys, uuid
from check_riffmaster import ptr, out, method, release, uint, u64, callback_type

mode, outfile, ghpath = sys.argv[1:]
log = open(outfile, "w", buffering=1)
api = ptr()
device = None
c.windll.ole32.CoInitializeEx(None, 0)
v4 = mode.startswith("v4")
if v4:
    iid=(c.c_ubyte*16).from_buffer_copy(uuid.UUID("f2daae4c-4d21-4250-8953-4f791e6279ab").bytes_le)
    lib=c.WinDLL(mode.split("=",1)[1] if "=" in mode else os.path.join(os.environ["WINDIR"], "System32", "GameInputRedist.dll"))
    hr=lib.GameInputInitialize(out(iid),out(api))
else:
    lib=c.WinDLL(os.path.join(os.environ["WINDIR"], "System32", "GameInput.dll"))
    hr=lib.GameInputCreate(out(api))
print("initialize",hex(hr & 0xffffffff),file=log)
if hr < 0: sys.exit(1)
kernel=c.WinDLL("kernel32",use_last_error=True)
kernel.OpenProcess.argtypes=[w.DWORD,w.BOOL,w.DWORD];kernel.OpenProcess.restype=w.HANDLE
kernel.CloseHandle.argtypes=[w.HANDLE]
kernel.QueryFullProcessImageNameW.argtypes=[w.HANDLE,w.DWORD,w.LPWSTR,c.POINTER(w.DWORD)]
c.windll.user32.GetForegroundWindow.restype=w.HWND
c.windll.user32.GetWindowThreadProcessId.argtypes=[w.HWND,c.POINTER(w.DWORD)]
last_hwnd = -1
in_game = False
def focused():
    global last_hwnd,in_game
    hwnd=c.windll.user32.GetForegroundWindow()
    if hwnd != last_hwnd:
        last_hwnd=hwnd; pid=w.DWORD()
        c.windll.user32.GetWindowThreadProcessId(hwnd,out(pid))
        h=kernel.OpenProcess(0x1000,False,pid.value)
        path=c.create_unicode_buffer(32768); n=w.DWORD(len(path))
        in_game=bool(h and kernel.QueryFullProcessImageNameW(h,0,path,out(n)) and path.value.casefold()==ghpath.casefold())
        if h: kernel.CloseHandle(h)
        print("GH3 focus",in_game,file=log)
    return in_game
def save(d):
    global device
    if not device:
        method(d,1,uint)(d); device=ptr(d)
        print("guitar connected", file=log)
token=u64()
if v4:
    method(api,13,None,c.c_bool)(api,True)
    cb=c.WINFUNCTYPE(None,u64,ptr,uint,ptr)
    @cb
    def found(t,ctx,e,d):
        if e==0 and tuple(method(d,i,c.c_ushort)(d) for i in (3,4))==(0x0e6f,0x0248): save(d)
    hr=method(api,8,c.c_long,ptr,uint,ptr,cb,c.POINTER(u64))(api,None,1,None,found,out(token))
else:
    method(api,21,None,uint)(api,0x40)
    @callback_type
    def found(t,ctx,d,ts,now,old):
        p=method(d,3,ptr)(d)
        if now&1 and tuple((c.c_ushort*2).from_address(p+4))==(0x0e6f,0x0248): save(d)
    hr=method(api,9,c.c_long,ptr,uint,uint,uint,ptr,callback_type,c.POINTER(u64))(api,None,1,1,2,None,found,out(token))
print("subscribed",hex(hr&0xffffffff),file=log)
buf=(c.c_ubyte*256)()
end=time.monotonic()+140
last=None
while time.monotonic()<end:
    game=focused()
    if device:
        reading=ptr()
        if method(api,4,c.c_long,uint,ptr,c.POINTER(ptr))(api,1,device,out(reading))>=0:
            rep=ptr()
            if method(reading,20 if v4 else 7,c.c_bool,c.POINTER(ptr))(reading,out(rep)):
                n=method(rep,6,c.c_size_t,c.c_size_t,ptr)(rep,len(buf),buf)
                state=(game,n,buf[0],buf[1],buf[5],buf[6]) if n>=7 else (game,n)
                if state!=last:
                    print("state",state,file=log);last=state
                release(rep)
            release(reading)
    time.sleep(.005)
if v4: method(api,9,c.c_bool,u64)(api,token)
else: method(api,13,c.c_bool,u64,u64)(api,token,1_000_000)
if device:release(device)
release(api)
