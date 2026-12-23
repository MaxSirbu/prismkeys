# Copyright (C) 2026 MaxSirbu. GPL-2.0-or-later, see LICENSE.
"""Makes src/PrismKeys/Keyboards.txt: which light is under which key, for the keyboards PrismKeys drives directly.

The facts come from OpenRGB's source (GPL-2.0-or-later, https://gitlab.com/CalcProgrammer1/OpenRGB). Usage:
    py tools/keyboards.py <folder with OpenRGB's Controllers, KeyboardLayoutManager and RGBController> [output file]

Every line of the output is either a set of lights,
    leds <name> <key>=<light>@<column>,<row> ...
where a key of "?" has no name and "!" marks one that only boards with the other kind of Enter have, or a model:
    <driver> | <vendor>:<product> | <interface>:<usage page>:<usage> ... | <name> | <settings> | <lights, ANSI> | <lights, ISO>
"""
import os, re, sys

SRC = sys.argv[1]
OUT = sys.argv[2] if len(sys.argv) > 2 else os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "src", "PrismKeys", "Keyboards.txt")
UNUSED = 0xFFFFFFFF


# ---- reading the tables

TOKEN = r'"(?:\\.|[^"\\])*"|[A-Za-z_]\w*(?:::\w+)*|0[xX][0-9A-Fa-f]+|\d+|\S'


class Source:
    """The constants and the tables of one or more C++ files."""
    names = {}

    def __init__(self, *files):
        self.const, self.table, self.text = dict(Source.names), {}, ""
        for f in files:
            with open(os.path.join(SRC, f), encoding="utf-8-sig", errors="replace") as h:
                t = h.read()
            t = re.sub(r'("(?:\\.|[^"\\])*")|/\*.*?\*/|//[^\n]*', lambda m: m.group(1) or " ", t, flags=re.S)
            for name, value in re.findall(r"^[ \t]*#[ \t]*define[ \t]+(\w+)[ \t]+([^\n]+?)[ \t]*$", t, flags=re.M):
                self.const.setdefault(name, self.value(re.findall(TOKEN, value)))
            t = re.sub(r"^[ \t]*#[^\n]*", "", t, flags=re.M)
            for body in re.findall(r"\benum\b[^{;]*\{([^}]*)\}", t):
                n = 0
                for part in filter(None, (p.strip() for p in body.split(","))):
                    name, _, v = part.partition("=")
                    n = self.value(re.findall(TOKEN, v)) if v.strip() else n
                    self.const.setdefault(name.strip(), n)
                    n = n + 1 if isinstance(n, int) else 0
            self.tokens = re.findall(TOKEN, t)
            self.scan()
            self.text += t

    def scan(self):
        """Every initialiser that is not inside a function."""
        t, i = self.tokens, 0
        while i < len(t):
            if t[i] != "{":
                i += 1
                continue
            j, name = i - 1, None
            while j > 0 and t[j] in ("=", "]", "[") or j > 0 and re.fullmatch(r"\w+", t[j]) and t[j - 1] == "[":
                j -= 1
            if j >= 1 and re.fullmatch(r"[A-Za-z_]\w*", t[j]) and (re.fullmatch(r"[\w:]+", t[j - 1]) or t[j - 1] in "*>") and t[j] not in ("const", "else", "do", "struct", "enum", "class") \
                    and t[j - 1] not in ("struct", "enum", "class", "namespace"):
                name = t[j]
            if name:
                try:
                    value, end = self.braces(i)
                    self.table.setdefault(name, value)
                    i = end
                    continue
                except ValueError:
                    pass
            if i >= 2 and t[i - 2] == "class":  # has tables of its own
                i += 1
                continue
            depth = 0
            while i < len(t):  # a function: skip it
                depth += (t[i] == "{") - (t[i] == "}")
                i += 1
                if depth == 0:
                    break

    def braces(self, i):
        out, part, t = [], [], self.tokens
        i += 1
        while True:
            if t[i] == "{":
                if part:
                    raise ValueError
                value, i = self.braces(i)
                out.append(value)
                if t[i] == ",":
                    i += 1
                elif t[i] != "}":
                    raise ValueError
                continue
            if t[i] in (",", "}"):
                if part:
                    out.append(self.value(part))
                part = []
                i += 1
                if t[i - 1] == "}":
                    return out, i
                continue
            if t[i] == ";":
                raise ValueError
            part.append(t[i])
            i += 1

    def value(self, part):
        part = [p for p in part if p not in ("&", "*", "(", ")", "unsigned", "int", "char")]
        if len(part) != 1:
            if part and part[0].startswith('"') and all(p.startswith('"') for p in part):
                return "".join(self.value([p]) for p in part)
            known = [str(self.value([p])) if re.fullmatch(r"[\w:]+", p) else p for p in part]
            if known and all(re.fullmatch(r"\d+|<|\|", p) for p in known):  # 1 << 3, A | B
                return eval("".join(known))
            return " ".join(part)
        p = part[0].split("::")[-1]
        if p.startswith('"'):
            return re.sub(r"\\(.)", r"\1", p[1:-1])
        if re.fullmatch(r"0[xX][0-9A-Fa-f]+|\d+", p):
            return int(p, 0)
        return self.const.get(p, p)

    def get(self, name):
        return self.table[name] if isinstance(name, str) and name in self.table else name


def key_names():
    with open(os.path.join(SRC, "RGBController", "RGBControllerKeyNames.cpp"), encoding="utf-8") as h:
        for name, value in re.findall(r'const char\*\s+(\w+)\s*=\s*"((?:\\.|[^"\\])*)"', h.read()):
            Source.names[name] = re.sub(r"\\(.)", r"\1", value)


IDS = {"Escape": "Esc", "Print Screen": "PrtSc", "Scroll Lock": "ScrLk", "Pause/Break": "Pause", "Page Up": "PgUp", "Page Down": "PgDn", "Caps Lock": "CapsLock",
       "\\ (ANSI)": "\\", "\\ (ISO)": "IsoKey", "#": "#", "Enter (ISO)": "Enter", "+": "=", "Num Lock": "NumLock", "Left Shift": "LShift", "Right Shift": "RShift",
       "Left Control": "LCtrl", "Right Control": "RCtrl", "Left Windows": "LWin", "Right Windows": "RWin", "Left Alt": "LAlt", "Right Alt": "RAlt", "Left Fn": "Fn", "Right Fn": "Fn",
       "Up Arrow": "Up", "Down Arrow": "Down", "Left Arrow": "Left", "Right Arrow": "Right"}
KNOWN = set("ABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789-=[]\\;'`,./#") | {f"F{i}" for i in range(1, 25)} | set(
    "Enter Esc Backspace Tab Space CapsLock PrtSc ScrLk Pause Insert Home PgUp Delete End PgDn Right Left Down Up NumLock Num/ Num* Num- Num+ NumEnter Num. Num= IsoKey Menu "
    "LCtrl LShift LAlt LWin RCtrl RShift RAlt RWin Fn".split()) | {f"Num{i}" for i in range(10)}


def key_id(name):
    """The name PrismKeys has for a key, or "?"."""
    if not name.startswith("Key: "):
        return "?"
    name = name[5:]
    if name.startswith("Number Pad "):
        name = "Num" + name[11:].replace("Enter", "Enter")
    name = IDS.get(name, name)
    return name if name in KNOWN else "?"


# ---- OpenRGB's KeyboardLayoutManager: zone, row, column, value, name, other name, what to do

class Layout:
    zones = None

    def __init__(self, kind, size, values):
        if Layout.zones is None:
            Layout.zones = Source("KeyboardLayoutManager/KeyboardLayoutManager.h", "KeyboardLayoutManager/KeyboardLayoutManager.cpp")
        z = Layout.zones
        self.keys = []  # [row, column, value, name]
        for bit, name in ((1, "main"), (2, "fn_row"), (4, "extras"), (8, "numpad")):
            if size & bit:
                for k in z.table["keyboard_zone_" + name]:
                    self.insert(self.of(k))
        for k, v in zip(self.keys, values[0] if values else []):
            k[2] = v
        self.change(z.table[kind][1])
        for which, edits in values[1] if values and len(values) > 1 else []:
            if which == {"ansi_qwerty": "KEYBOARD_LAYOUT_ANSI_QWERTY", "iso_qwerty": "KEYBOARD_LAYOUT_ISO_QWERTY"}[kind] or which == z.const[
                    {"ansi_qwerty": "KEYBOARD_LAYOUT_ANSI_QWERTY", "iso_qwerty": "KEYBOARD_LAYOUT_ISO_QWERTY"}[kind]]:
                for k in edits:
                    self.swap(self.of(k))
        if size == 1:
            self.remove_row(0)
            self.swap(self.of(z.table["keyboard_zone_fn_row"][0]))

    @staticmethod
    def of(k):
        return [k[1], k[2], k[3], k[4]]

    def change(self, edits):
        for k in edits:
            op = k[6]
            op = {v: n for n, v in Layout.zones.const.items() if n.startswith("KEYBOARD_OPCODE_")}.get(op, op)
            k = self.of(k)
            if op.endswith("INSERT_SHIFT_RIGHT"): self.insert(k)
            elif op.endswith("SWAP_ONLY"): self.swap(k)
            elif op.endswith("REMOVE_SHIFT_LEFT"): self.remove(k)
            elif op.endswith("REMOVE_ROW"): self.remove_row(k[0])
            elif op.endswith("INSERT_ROW"):
                if k[0] < self.rows():
                    at = next(i for i, o in enumerate(self.keys) if k[0] <= o[0])
                    for o in self.keys[at:]: o[0] += 1
                    self.swap(k)
            elif not op.endswith("ADD_ALT_NAME"): raise ValueError(op)

    def rows(self):
        return max((k[0] for k in self.keys), default=-1) + 1

    def insert(self, k):
        at = next((i for i, o in enumerate(self.keys) if k[0] < o[0] or k[0] == o[0] and k[1] <= o[1]), len(self.keys))
        if at == len(self.keys):
            self.keys.append(k)
            return
        if k[3]:
            self.keys.insert(at, k)
            at += 1
        for o in self.keys[at:]:
            if o[0] == k[0] and o[1] >= k[1]: o[1] += 1
            if o[0] > k[0]: break

    def swap(self, k):
        if not self.keys:
            self.keys.append(k)
            return
        for i, o in enumerate(self.keys):
            if o[0] == k[0] and o[1] == k[1]:
                if k[3]: o[2], o[3] = k[2], k[3]
                else: del self.keys[i]
                return
            if o[0] > k[0] or o[0] == k[0] and o[1] > k[1]:
                if k[3]: self.keys.insert(i, k)
                return
        if k[3]: self.keys.append(k)  # OpenRGB drops these, so its BlackWidow V3 Mini has no Down and Right

    def remove(self, k):
        for i, o in enumerate(self.keys):
            if o[0] != k[0] or o[1] < k[1]: continue
            if o[1] == k[1]: del self.keys[i]
            for o in self.keys[i:]:
                if o[0] != k[0]: break
                o[1] -= 1
            return

    def remove_row(self, row):
        if row >= self.rows(): return
        self.keys = [k for k in self.keys if k[0] != row]
        for k in self.keys:
            if k[0] > row: k[0] -= 1


# ---- writing

sets, models = {}, []


# keys that OpenRGB's tables leave out, numbered as on the models made alike
MISSING = {"huntsman_v3_pro": [("Key: Right Arrow", 127, 17, 5)],
           "origins2": [("Key: \\ (ANSI)", 28, 13, 1)],
           "asusrogstrixscopetkl": [("Key: I", 74, None, None), ("Key: K", 75, None, None), ("Key: Left Windows", 21, None, None), ("Key: Left Alt", 29, None, None)]}


def lights(name, leds, iso=None):
    """leds: (OpenRGB's name of the light, its number, column, row). iso: whether the board is known to be one; None when it cannot be told."""
    out, used = [], set()
    leds = leds + MISSING.get(name.replace("_iso", ""), [])
    both = any(key_id(n) == "\\" for n, *_ in leds) and any(key_id(n) in ("IsoKey", "#") for n, *_ in leds)
    enters = sum(key_id(n) == "Enter" for n, *_ in leds)
    for n, at, column, row in leds:
        key, mark = key_id(n), ""
        if both and iso is None and (key in ("IsoKey", "#") or n == "Key: Enter (ISO)" and enters > 1): mark = "!"
        if both and iso is False and key in ("IsoKey", "#"): continue
        if both and iso is True and n in ("Key: \\ (ANSI)", "Key: \\"): continue
        if at in used: continue
        used.add(at)
        out.append(mark + ("\\" if key == "#" else key).replace("=", "eq") + f"={at}" + (f"@{column},{row}" if column is not None else ""))
    line = " ".join(out)
    for known, text in sets.items():
        if text == line: return known
    if name in sets: name = next(f"{name}{i}" for i in range(2, 99) if f"{name}{i}" not in sets)
    sets[name] = line
    return name


def from_map(names, cells, value=lambda i: i):
    """A list of names and OpenRGB's map of which of them is in which row and column."""
    where = {}
    for r, row in enumerate(cells):
        for c, i in enumerate(row):
            if i != UNUSED: where.setdefault(i, (c, r))
    return [(n, value(i), *where.get(i, (None, None))) for i, n in enumerate(names) if n]


def model(driver, ids, channels, name, settings, ansi, iso=""):
    models.append((driver, "%04X:%04X" % ids, " ".join(":".join("*" if v is None else "%X" % v for v in c) for c in channels), name, settings, ansi, iso))


def detectors(source, functions):
    """product number -> name and channels, from the lines that register a keyboard."""
    found = {}
    for kind, args in re.findall(r"REGISTER_HID_DETECTOR_(\w+)\s*\(([^;]*)\)\s*;", source.text):
        parts = re.findall(r'"(?:\\.|[^"\\])*"|[^,\s]+', args)
        if parts[1] not in functions: continue
        v = [source.value([p]) for p in parts]
        given = dict(zip(kind, v[4:])) if re.fullmatch("I?P?U?", kind) else {}
        channel = tuple(given.get(letter) for letter in "IPU")
        found.setdefault((v[2], v[3]), (v[0], []))[1].append(channel)
    return found


def tidy(name):
    return re.sub(r" *\((Wired|USB|HP|USB Cable)\)| USB$", "", name).replace("PLATINUM", "Platinum").replace("RAPIDFIRE", "Rapidfire").replace("Blackwidow", "BlackWidow").strip()


def razer():
    s = Source("Controllers/RazerController/RazerController/RazerController.h", "Controllers/RazerController/RazerDevices.h", "Controllers/RazerController/RazerDevices.cpp", "Controllers/RazerController/RazerControllerDetect.cpp")
    where = detectors(s, {"DetectRazerControllers"})
    for name in s.table["razer_device_list"]:
        d = s.get(name)
        if not isinstance(d, list) or d[2] != "DEVICE_TYPE_KEYBOARD" and d[2] != s.const.get("DEVICE_TYPE_KEYBOARD"): continue
        title, pid, _, matrix, transaction, led, rows, cols, zones, layout = d
        if "Wireless" in title or (0x1532, pid) not in where or "Blade" in title: continue
        if rows > 1 and not isinstance(s.get(layout), list) and "Overwatch" not in title: continue  # nobody has mapped its keys yet
        kind = {v: k for k, v in s.const.items() if k.startswith("RAZER_MATRIX_TYPE")}.get(matrix, matrix).split("_")[-1].lower()
        def made(which):
            leds, first = [], 0
            for n, z in enumerate(zones):
                z = s.get(z)
                if not isinstance(z, list): break
                zone, kind, height, width = z
                lay = s.get("razer_blackwidow_chroma_layout" if "Overwatch" in title else layout)
                if n == 0 and (kind == "ZONE_TYPE_MATRIX" or kind == s.const.get("ZONE_TYPE_MATRIX")) and isinstance(lay, list):
                    size = lay[0]
                    size = Layout.zones.const.get(size, size) if Layout.zones and isinstance(size, str) else size
                    k = Layout(which, sizes(size), lay[1])
                    k.change(lay[2])
                    leds += [(n, first + r * width + c, c, r) for r, c, _, n in k.keys if r < height and c < width]
                else:
                    leds += [("", first + i, i % width * cols // width if n else None, zones_rows if n else None) for i in range(height * width)]  # glow around the board
                if n == 0: zones_rows = height
                first += height * width
            return leds
        a, i = lights(name.replace("_device", ""), made("ansi_qwerty"), False), lights(name.replace("_device", "") + "_iso", made("iso_qwerty"), True)
        model("razer", (0x1532, pid), where[(0x1532, pid)][1], tidy(title), f"{kind},{transaction:X},{led:X},{rows},{cols}", a, i)


def sizes(size):
    if isinstance(size, int): return size
    bits = {"EMPTY": 0, "FULL": 15, "TKL": 7, "SEVENTY_FIVE": 3, "SIXTY": 1, "MAIN": 1, "FN_ROW": 2, "EXTRA": 4, "NUMPAD": 8}
    return sum(bits[re.sub(r"KEYBOARD_(SIZE|ZONE)_", "", part)] for part in size.split(" | "))


def corsair():
    folder = "Controllers/CorsairPeripheralController/"
    look, wire = Source(folder + "RGBController_CorsairPeripheral.cpp"), Source(folder + "CorsairPeripheralController.cpp")
    find = Source(folder + "CorsairPeripheralController.h", folder + "CorsairPeripheralControllerDetect.cpp")
    kinds = {0x1B2D: "plat", 0x1B82: "plat", 0x1B11: "k95", 0x1B33: "lux", 0x1B38: "mk2", 0x1B49: "mk2", 0x1B6B: "mk2", 0x1B55: "mk2", 0x1B48: "mk2", 0x1B4F: "k68"}
    tables = {"plat": ("led_names_k95_plat", "matrix_map_k95_platinum", "keys_k95_plat"), "k95": ("led_names_k95", "matrix_map_k95", "keys_k95"),
              "lux": ("led_names_k70_lux_rgb", "matrix_map_k70_lux_rgb", "keys_k70_mk2"), "mk2": ("led_names_k70_mk2", "matrix_map_k70_mk2", "keys_k70_mk2")}
    for (vendor, pid), (name, channels) in detectors(find, {"DetectCorsairPeripheralControllers"}).items():
        if not re.search(r"K\d|Strafe", name) or "K55" in name or re.search(r"LUX$|RED|Red$", name): continue  # the last ones have red lights only
        kind = kinds.get(pid, "normal")
        names, cells, keys = tables.get(kind, ("led_names", "matrix_map", "keys"))
        keys = wire.table[keys]
        leds = [l for l in from_map(look.table[names][:len(keys)], look.table[cells], lambda i: keys[i])]
        european = {"Key: / (ISO)": "Key: \\ (ISO)", "Key: \\ (ISO)": "Key: #"}  # here these names stand for the keys beside the left Shift and beside Enter
        leds = [(european.get(l[0], l[0]), *l[1:]) for l in leds]
        small = "K65" in name  # numbered like the big ones, without the number pad
        if small: leds = [l for l in leds if not l[0].startswith("Key: Num")]
        model("corsair", (vendor, pid), channels, tidy(name), kind, *(lights("corsair_" + kind + "_tkl" * small + end, leds, end != "") for end in ("", "_iso")))


def corsair2():
    folder = "Controllers/CorsairPeripheralV2Controller/"
    s = Source(folder + "CorsairPeripheralV2Devices.h", folder + "CorsairPeripheralV2Devices.cpp", folder + "CorsairPeripheralV2ControllerDetect.cpp")
    hard, soft = detectors(s, {"DetectCorsairV2HardwareControllers"}), detectors(s, {"DetectCorsairV2SoftwareControllers"})
    pinned = {0x1B7C, 0x1BC5, 0x1B7D, 0x1BB6, 0x1BD3, 0x1BB3, 0x1BAF, 0x1BD4}
    for name, d in list(s.table.items()):
        if not name.endswith("_device") or not isinstance(d, list) or len(d) != 8: continue
        pid, kind, rows, cols, zones, layout, command, packet = d
        key = (0x1B1C, pid)
        if key not in hard and key not in soft or not re.search(r" K\d", (hard.get(key) or soft[key])[0]): continue
        title, channels = hard.get(key) or soft[key]
        lay = s.get(layout)
        def made(which):
            if not isinstance(lay, list): return [("", i, None, None) for i in range(rows * cols)]  # zones, left to right
            k = Layout(which, sizes(lay[0]), [s.get(lay[1][0])] + lay[1][1:] if lay[1] else [])
            k.change(lay[2])
            return [(n, v, c, r) for r, c, v, n in k.keys]
        title = tidy(title).replace("PRO", "Pro").replace("MINI WIRELESS", "Mini").replace("LOW PROFILE", "Low Profile")
        model("corsair2", key, channels, title, f"{'planes' if key in soft else 'pinned' if pid in pinned else 'auto'},{command:X},{packet}",
              lights(name.replace("_device", ""), made("ansi_qwerty"), False), lights(name.replace("_device", "") + "_iso", made("iso_qwerty"), True))


def hyperx():
    top = "Controllers/HyperXKeyboardController/"
    def files(folder, *extra):
        return Source(*(f"{top}{folder}/{f}" for f in (f"RGBController_{folder[:-10]}.cpp", f"{folder}.cpp", *extra)))
    def detect(folder):
        s = Source(*sorted(f"{top}{folder}/{f}" for f in os.listdir(os.path.join(SRC, top, folder)) if f.endswith("Detect.cpp")))
        everything = {f for f in re.findall(r"\bDetect\w+", s.text)}
        return {k: (n, [c for c in ch if c[0] != 0] or ch) for k, (n, ch) in detectors(s, everything).items()}  # Windows keeps interface 0 to itself
    def spread(skip, count):
        """The numbers left when the skipped ones are taken out."""
        out, n = [], 0
        while len(out) < count:
            if n not in skip: out.append(n)
            n += 1
        return out

    s = files("HyperXAlloyElite2Controller")
    names = s.table["led_names"]
    at = spread(s.table["SKIP_INDICES"], len(names))
    for ids, (name, channels) in detect("HyperXAlloyElite2Controller").items():
        model("hyperx4", ids, channels, tidy(name), "9,0", lights("elite2", from_map(names, s.table["matrix_map"], lambda i: at[i])))
    s = files("HyperXAlloyOriginsController")
    names = s.table["led_names"]
    at = list(range(len(names)))
    for i in s.table["skip_idx"]: at = [a + 1 if a >= i else a for a in at]
    for ids, (name, channels) in detect("HyperXAlloyOriginsController").items():
        model("hyperx4", ids, channels, tidy(name), "9,9", lights("origins", from_map(names, s.table["matrix_map"], lambda i: at[i])))
    s = files("HyperXAlloyOrigins60and65Controller")
    for ids, (name, channels) in detect("HyperXAlloyOrigins60and65Controller").items():
        n = "65" if "65" in name else "60"
        model("hyperx4", ids, channels, tidy(name), "5,5", lights("origins" + n, from_map(s.table["led_names_" + n], s.table["matrix_map_" + n])))
    s = files("HyperXAlloyOriginsCoreController")
    k = Layout("ansi_qwerty", 7, [s.table["hyperx_core_default_values"], []])
    for ids, (name, channels) in detect("HyperXAlloyOriginsCoreController").items():
        model("hyperxcore", ids, channels, tidy(name), "", lights("core", [(n, v, c, r) for r, c, v, n in k.keys]))
    s = files("HyperXOrigins2_65Controller")
    for ids, (name, channels) in detect("HyperXOrigins2_65Controller").items():
        model("hyperx44", ids, channels, tidy(name), "", lights("origins2", from_map(s.table["led_names"], s.table["matrix_map"])))
    for folder, driver in (("HyperXAlloyFPSController", "hyperxfps"), ("HyperXAlloyEliteController", "hyperxelite")):
        s = files(folder)
        keys = s.table["keys"]
        # lights past the keys: the strip and the media keys, numbered from 1000
        leds = from_map(s.table["led_names"], s.table["matrix_map"], lambda i: keys[i] if i < 106 else 1000 + i - 106)
        for ids, (name, channels) in detect(folder).items():
            model(driver, ids, channels, tidy(name), "", lights(driver[6:], leds))


def asus():
    folder = "Controllers/AsusAuraUSBController/AsusAuraKeyboardController/"
    s = Source(folder + "AsusAuraKeyboardLayouts.h", folder + "AsusAuraKeyboardControllerDetect.cpp")
    code = Source(folder + "RGBController_AsusAuraKeyboard.cpp").text
    body = code[code.index("::SetupZones"):]
    tables, waiting = {}, []
    for case, table in re.findall(r"case\s+(\w+_PID)\s*:|keyboard_ptr\s*=\s*&(\w+)", body):
        if case: waiting.append(case)
        else:
            for c in waiting: tables.setdefault(s.const[c], table)
            waiting = []
    for (vendor, pid), (name, channels) in detectors(s, {"DetectAsusAuraUSBKeyboard"}).items():
        if re.search(r"2\.4GHz|\(Wireless\)", name): continue
        if "Claymore" in name:
            choices = ("AsusClaymoreNoNumpadLayouts", "AsusClaymoreNumpadRightLayouts", "AsusClaymoreNumpadLeftLayouts")
        else: choices = (tables.get(pid, "AsusTUFK7Layouts"),)
        ansi, iso = [], []
        for table in choices:
            entry = {k: v for k, v in s.table[table]}
            def made(number, kind):
                if s.const[number] not in entry: return None
                cells, count, rows, cols, leds = entry[s.const[number]]
                cells = s.get(cells)
                where = {} if pid in (0x1945, 0x1899) else {i: (n % cols, n // cols) for n, i in reversed(list(enumerate(v for r in cells for v in r))) if i != UNUSED}
                return lights(re.sub(r"Layouts$", "", table).lower() + kind, [(n, v, *where.get(i, (None, None))) for i, (n, v) in enumerate(leds)], kind != "")
            us, uk = made("ASUS_TUF_K7_LAYOUT_US", ""), made("ASUS_TUF_K7_LAYOUT_UK", "_iso")
            if us is None and "96rx" in table.lower():  # only listed with a tall Enter; the rest is as on the one without RX
                sets[us := uk.replace("_iso", "")] = re.sub(r"IsoKey=\S+ ", "", sets[uk]).replace("\\=99@12,3", "\\=106@13,2")
            ansi.append(us or uk)
            iso.append(uk or us)
        model("asus", (vendor, pid), channels, tidy(name).replace("ASUS ", "Asus "), ("claymore" if len(choices) > 1 else "zones" if pid in (0x1945, 0x1899) else ""), ",".join(ansi), ",".join(iso))


def wooting():
    folder = "Controllers/WootingKeyboardController/"
    s = Source(folder + "RGBController_WootingKeyboard.cpp")
    def made(name, names, cells):
        return lights("wooting_" + name, [(n, v, c, r) for r, (row, ns) in enumerate(zip(s.table[cells], s.table[names])) for c, (v, n) in enumerate(zip(row, ns)) if v != UNUSED])
    one, two = made("one", "led_names_tkl", "matrix_map_tkl"), made("two", "led_names_full", "matrix_map_full")
    sixty, eighty, three = made("60", "led_names_60HE", "matrix_map_60"), made("80", "led_names_80HE", "matrix_map_80HE"), made("3", "led_names_3pad", "matrix_map_3pad")
    model("wooting", (0x03EB, 0xFF01), [(None, 0x1337, None)], "Wooting One", "old", one)
    model("wooting", (0x03EB, 0xFF02), [(None, 0x1337, None)], "Wooting Two", "old", two)
    for pid, name, which in ((0x1100, "One", one), (0x1200, "Two", two), (0x1210, "Two LE", two), (0x1220, "Two HE", two), (0x1230, "Two HE", two), (0x1300, "60HE", sixty), (0x1310, "60HE", sixty),
                             (0x1320, "60HE+", sixty), (0x1340, "60HE v2", sixty), (0x1400, "80HE", eighty), (0x1510, "UwU RGB", three)):
        for mode in range(3):  # how it shows itself to games
            model("wooting", (0x31E3, pid + mode), [(None, 0x1337, None), (None, 0xFF55, None)], "Wooting " + name, "", which)


def steelseries():
    folder = "Controllers/SteelSeriesController/"
    names = Source(folder + "SteelSeriesApexRegions.h").table["led_names"]
    keys = Source(folder + "SteelSeriesApexController/SteelSeriesApexController.cpp").table["keys"]
    m750 = Source(folder + "SteelSeriesApexMController/SteelSeriesApexMController.cpp").table["keys_m"]
    find = Source(folder + "SteelSeriesDevices.h", folder + "SteelSeriesControllerDetect.cpp")
    protocol = Source(folder + "SteelSeriesApexController/SteelSeriesApexController.h")
    full = [(n, k, None, None) for n, k in zip(names, keys)]
    tkl = [l for l in full if not l[0].startswith("Key: Number Pad") and l[0] != "Key: Num Lock"]
    row = {"Key: Print Screen", "Key: Scroll Lock", "Key: Pause/Break", "Key: Insert", "Key: Delete", "Key: Home", "Key: End", "Key: Page Up", "Key: Page Down", "Key: `"}
    mini = [l for l in tkl if l[0] not in row and "Arrow" not in l[0] and not re.match(r"Key: F\d", l[0])]
    for (vendor, pid), (name, channels) in detectors(find, {"DetectSteelSeriesApex"}).items():
        if "Wireless" in name: continue
        size = 513 if pid in (0x1634, 0x1620) else 643
        new = 3 if pid == 0x1642 else 2 if pid in (0x1628, 0x1634, 0x1620) else 1
        kind, leds = ("mini", mini) if "Mini" in name else ("tkl", tkl) if "TKL" in name else ("full", full)
        model("steelseries", (vendor, pid), channels, tidy(name), f"{new},{size}", lights("apex_" + kind, leds))
    old = [n for n in names if n not in names[89:94]]  # the M750's numbers are from before the Japanese keys were added
    model("steelm", (0x1038, 0x0616), [(2, None, None)], "SteelSeries Apex M750", "", lights("m750", [(old[k], i, None, None) for i, k in enumerate(m750) if isinstance(k, int) and k < len(old)]))
    model("steelzones", (0x1038, 0x161A), [(3, None, None)], "SteelSeries Apex 3", "ten", lights("ten", [("", i, None, None) for i in range(10)]))
    model("steelzones", (0x1038, 0x1622), [(1, 0xFFC0, 1)], "SteelSeries Apex 3 TKL", "eight", lights("eight", [("", i, None, None) for i in range(8)]))


def others():
    s = Source("Controllers/DuckyKeyboardController/RGBController_DuckyKeyboard.cpp")
    for pid, name, cells in ((0x0348, "Ducky Shine 7 / One 2 RGB", "matrix_map"), (0x0356, "Ducky One 2 RGB TKL", "matrix_map_tkl")):
        leds = [l for l in from_map(s.table["led_names"], s.table[cells]) if l[2] is not None]
        model("ducky", (0x04D9, pid), [(1, None, None)], name, "", lights("ducky", leds))
    s = Source("Controllers/DuckyKeyboardController/DuckyOneSeriesController/RGBController_DuckyOneSeries.cpp")
    both = [[u if e == UNUSED else e for e, u in zip(*rows)] for rows in zip(s.table["matrix_map_eu"], s.table["matrix_map_us"])]
    a = from_map(s.table["led_names"], both)
    for l in from_map(s.table["led_names"], s.table["matrix_map_us"]): a = [l if o[1] == l[1] and o[2] is None else o for o in a]
    model("duckyone", (0x04D9, 0x0245), [(1, 0xFF00, None)], "Ducky One RGB", "", lights("duckyone", [l for l in a if l[2] is not None]))

    s = Source("Controllers/SkyloongController/RGBController_SkyloongGK104Pro.cpp")
    k = Layout("ansi_qwerty", 15, [s.table["keyboard_offset_values"][0], []])
    k.change([[0, 4, 12, 0, "Key: Right Shift", "", "KEYBOARD_OPCODE_REMOVE_SHIFT_LEFT"], [0, 4, 14, 0, "", "", "KEYBOARD_OPCODE_INSERT_SHIFT_RIGHT"],
              [0, 5, 4, 114, "Key: Left Space", "", "KEYBOARD_OPCODE_SWAP_ONLY"], [0, 5, 8, 118, "Key: Right Space", "", "KEYBOARD_OPCODE_SWAP_ONLY"]])
    model("skyloong", (0x1EA7, 0x0907), [(1, None, None)], "Skyloong GK104 Pro", "", lights("gk104", [(n, v, c, r) for r, c, v, n in k.keys]))

    folder = "Controllers/ValkyrieKeyboardController/"
    s, w = Source(folder + "RGBController_ValkyrieKeyboard.cpp"), Source(folder + "ValkyrieKeyboardController.h")
    for mi, name, names, cells, keys in ((3, "Valkyrie VK99 Pro", "led_names", "matrix_map", "key_code_99"), (2, "Valkyrie VK99", "normal_led_names", "normal_matrix_map", "key_code_103")):
        codes = w.table[keys]
        model("valkyrie", (0x05AC, 0x024F), [(mi, 0xFF13, 1)], name, "", lights("valkyrie", from_map(s.table[names], s.table[cells], lambda i: codes[i])))

    s = Source("Controllers/AnnePro2Controller/RGBController_AnnePro2.cpp")
    real, at = [], 0
    for i in range(61):
        real.append(at)
        at += 1 + (1 if i in (40, 41, 52, 53, 60) else 2 if i in (55, 56) else 0)
    leds = from_map([n for n, _ in s.table["led_names"]], s.table["matrix_map"], lambda i: real[i])
    for ids in ((0x04D9, 0x8008), (0x04D9, 0x8009), (0x04D9, 0xA292), (0x04D9, 0xA293), (0x3311, 0xA297)):
        model("annepro", ids, [(1, None, None)], "Anne Pro 2", "", lights("annepro", leds))


key_names()
razer(); corsair(); corsair2(); hyperx(); asus(); wooting(); steelseries(); others()
with open(OUT, "w", encoding="utf-8", newline="\n") as h:
    h.write("# Made by tools/keyboards.py from the source of OpenRGB (GPL-2.0-or-later, https://gitlab.com/CalcProgrammer1/OpenRGB). Not edited by hand.\n")
    for name, line in sets.items(): h.write(f"leds {name} {line}\n")
    for m in models: h.write(" | ".join(m) + "\n")
print(len(sets), "sets of lights,", len(models), "models,", os.path.getsize(OUT), "bytes")
