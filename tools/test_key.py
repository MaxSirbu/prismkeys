"""Aula F75 (wired, 258A:010C) - live lighting test.

Sends only two commands:
  06 82 01 00 01 00 06 00   read the 6-byte model id (same query OemDrv.exe makes)
  06 08 00 00 01 00 7A 01   live colour frame, 126 x RGB; not stored by the keyboard

Usage: py test_key.py KEY [SECONDS] [RRGGBB]
       py test_key.py --id
Key names are looked up in the vendor's KB.ini: set AULA_KB_INI to its full path.
"""
import ctypes as C
import os
import re
import subprocess
import sys
import time
from ctypes import wintypes as W

KB_INI = os.environ.get("AULA_KB_INI", "")  # Dev\kb\1\KB.ini in the folder of the Aula software
REPORT_LEN = 520
LED_COUNT = 126
MODEL_F75 = bytes([3, 0, 0, 0, 0, 0xCD])  # "Psd" in KB.ini

k32 = C.WinDLL("kernel32", use_last_error=True)
hid = C.WinDLL("hid", use_last_error=True)
k32.CreateFileW.restype = W.HANDLE
k32.CreateFileW.argtypes = [W.LPCWSTR, W.DWORD, W.DWORD, C.c_void_p, W.DWORD, W.DWORD, W.HANDLE]
k32.CloseHandle.argtypes = [W.HANDLE]
k32.CreateMutexW.argtypes = [C.c_void_p, W.BOOL, W.LPCWSTR]
k32.CreateMutexW.restype = W.HANDLE
for fn in (hid.HidD_SetFeature, hid.HidD_GetFeature):
    fn.argtypes = [W.HANDLE, C.c_void_p, W.ULONG]
    fn.restype = W.BOOLEAN


def find_path():
    """The vendor collection with the 520-byte feature report is MI_01 / COL06."""
    out = subprocess.run(
        ["powershell", "-NoProfile", "-Command",
         "(Get-PnpDevice -PresentOnly | ? InstanceId -like 'HID\\VID_258A&PID_010C&MI_01&COL06*').InstanceId"],
        capture_output=True, text=True).stdout.split()
    if len(out) != 1:
        sys.exit(f"Expected exactly one F75 lighting interface, found {len(out)}")
    return "\\\\?\\" + out[0].replace("\\", "#") + "#{4d1e55b2-f16f-11cf-88cb-001111000030}"


class Keyboard:
    def __init__(self):
        self.refused = 0
        self.h = k32.CreateFileW(find_path(), 0xC0000000, 3, None, 3, 0, None)
        if self.h == W.HANDLE(-1).value:
            raise C.WinError(C.get_last_error())

    def close(self):
        k32.CloseHandle(self.h)

    def _set(self, data):
        """Retry like OemDrv.exe does (3 tries, 200 ms apart): a busy keyboard refuses a packet."""
        buf = (C.c_ubyte * REPORT_LEN)(*data)
        for attempt in range(3):
            if hid.HidD_SetFeature(self.h, buf, REPORT_LEN):
                return
            err = C.get_last_error()
            self.refused += 1
            if attempt < 2:
                time.sleep(0.2)
        raise C.WinError(err)

    def model(self):
        self._set([0x06, 0x82, 0x01, 0x00, 0x01, 0x00, 0x06, 0x00])
        time.sleep(0.02)
        buf = (C.c_ubyte * REPORT_LEN)(0x06)
        if not hid.HidD_GetFeature(self.h, buf, REPORT_LEN):
            raise C.WinError(C.get_last_error())
        return bytes(buf[:8]), bytes(buf[8:14])

    def frame(self, leds):
        """leds: {index: (r, g, b)}; every other key is off."""
        data = bytearray(REPORT_LEN)
        data[:8] = bytes([0x06, 0x08, 0x00, 0x00, 0x01, 0x00, 0x7A, 0x01])
        for i, rgb in leds.items():
            if not 0 <= i < LED_COUNT:
                raise ValueError(i)
            data[8 + i * 3: 11 + i * 3] = bytes(rgb)
        self._set(data)


def key_index(name):
    """KB.ini: a ';Name' comment followed by 'Kn=x0,y0,x1,y1, type,code,0,INDEX'."""
    if not os.path.isfile(KB_INI):
        sys.exit("Set AULA_KB_INI to the full path of KB.ini from the Aula software.")
    text = open(KB_INI, encoding="latin-1").read()
    for label, idx in re.findall(r"^;(.+?)\s*\n\s*K\d+=.*,(\d+)\s*$", text, re.M):
        if label.strip().lower() == name.lower():
            return int(idx)
    sys.exit(f"Key {name!r} not found in KB.ini")


def main():
    args = sys.argv[1:]
    if not args:
        sys.exit(__doc__)
    if "oemdrv.exe" in subprocess.run(["tasklist"], capture_output=True, text=True).stdout.lower():
        sys.exit("Close the Aula software first.")
    mutex = k32.CreateMutexW(None, False, "PrismKeysLive")  # held until the process exits
    if not mutex or C.get_last_error() == 183:  # ERROR_ALREADY_EXISTS
        sys.exit("Another lighting test is already running.")
    kb = Keyboard()
    try:
        head, model = kb.model()
        print("reply header", head.hex(" "), "| model", model.hex(" "))
        if model != MODEL_F75:
            sys.exit("Not the expected F75 model id - no colours sent.")
        if args[0] == "--id":
            return
        seconds = float(args[1]) if len(args) > 1 else 5
        rgb = bytes.fromhex(args[2] if len(args) > 2 else "FF0000")
        idx = key_index(args[0])
        print(f"key {args[0]} = LED {idx}, colour {rgb.hex()}, {seconds:g}s")
        n, worst, start = 0, 0.0, time.perf_counter()
        while (t := time.perf_counter()) - start < seconds:
            kb.frame({idx: rgb})
            worst = max(worst, time.perf_counter() - t)
            n += 1
            time.sleep(0.03)
        print(f"{n} frames accepted, slowest {worst * 1000:.1f} ms, {kb.refused} refused and retried")
    finally:
        kb.close()


if __name__ == "__main__":
    main()
