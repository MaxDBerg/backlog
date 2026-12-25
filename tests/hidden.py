# Runs a program on a desktop nobody sees, so tests don't get in the way. Reads "close" (like the X button) or "kill" from standard input.
import ctypes as C, ctypes.wintypes as W, os, subprocess, sys, threading

u, k = C.WinDLL("user32", use_last_error=True), C.WinDLL("kernel32", use_last_error=True)
u.CreateDesktopW.restype = W.HANDLE
u.EnumDesktopWindows.argtypes = [W.HANDLE, C.c_void_p, W.LPARAM]
u.PostMessageW.argtypes = [W.HWND, W.UINT, W.WPARAM, W.LPARAM]
k.WaitForSingleObject.argtypes = [W.HANDLE, W.DWORD]
k.TerminateProcess.argtypes = [W.HANDLE, W.UINT]
class SI(C.Structure): _fields_ = [("cb", W.DWORD), ("r", W.LPWSTR), ("desk", W.LPWSTR), ("t", W.LPWSTR)] + [(f"d{i}", W.DWORD) for i in range(8)] + [("w", W.WORD), ("c", W.WORD), ("r2", C.c_void_p), ("i", W.HANDLE), ("o", W.HANDLE), ("e", W.HANDLE)]
class PI(C.Structure): _fields_ = [("p", W.HANDLE), ("t", W.HANDLE), ("pid", W.DWORD), ("tid", W.DWORD)]

name = f"backlogtest{os.getpid()}"
desk = u.CreateDesktopW(name, None, None, 0, 0x10000000, None)
assert desk, C.get_last_error()
si, pi = SI(cb=C.sizeof(SI), desk="winsta0\\" + name), PI()
assert k.CreateProcessW(None, C.create_unicode_buffer(subprocess.list2cmdline(sys.argv[1:])), None, None, False, 0, None, None, C.byref(si), C.byref(pi)), C.get_last_error()

def commands():
    for line in sys.stdin:
        if line.strip() == "kill": k.TerminateProcess(pi.p, 1)
        if line.strip() == "close":
            def each(h, _):
                pid = W.DWORD(); u.GetWindowThreadProcessId(h, C.byref(pid))
                if pid.value == pi.pid and u.IsWindowVisible(h): u.PostMessageW(h, 0x10, 0, 0)
                return True
            cb = C.WINFUNCTYPE(W.BOOL, W.HWND, W.LPARAM)(each)
            u.EnumDesktopWindows(desk, C.cast(cb, C.c_void_p), 0)
threading.Thread(target=commands, daemon=True).start()
k.WaitForSingleObject(pi.p, 110000)
os._exit(0)
