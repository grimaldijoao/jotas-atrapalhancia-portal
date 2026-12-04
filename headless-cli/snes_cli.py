#!/usr/bin/env python3
"""Small, windowless libretro host for deterministic SNES experiments."""
import argparse
from contextlib import contextmanager
import ctypes as C
import hashlib
import json
import os
import sys
import zipfile
from pathlib import Path

BUTTONS = {name: i for i, name in enumerate(
    "B Y SELECT START UP DOWN LEFT RIGHT A X L R".split())}
PTR = C.c_void_p
U = C.c_uint
SIZE = C.c_size_t
ENV = C.CFUNCTYPE(C.c_bool, U, PTR)
VIDEO = C.CFUNCTYPE(None, PTR, U, U, SIZE)
AUDIO = C.CFUNCTYPE(None, C.c_int16, C.c_int16)
BATCH = C.CFUNCTYPE(SIZE, PTR, SIZE)
POLL = C.CFUNCTYPE(None)
INPUT = C.CFUNCTYPE(C.c_int16, U, U, U, U)

class GameInfo(C.Structure):
    _fields_ = [("path", C.c_char_p), ("data", PTR), ("size", SIZE),
                ("meta", C.c_char_p)]

class CoreInfo(C.Structure):
    _fields_ = [("name", C.c_char_p), ("version", C.c_char_p),
                ("extensions", C.c_char_p), ("need_fullpath", C.c_bool),
                ("block_extract", C.c_bool)]

@contextmanager
def core_diagnostics():
    """Keep native core messages out of the machine-readable JSON channel."""
    libc = C.CDLL("msvcrt" if os.name == "nt" else None)
    libc.fflush.argtypes = [C.c_void_p]
    libc.fflush.restype = C.c_int
    sys.stdout.flush()
    libc.fflush(None)
    original = os.dup(1)
    try:
        os.dup2(2, 1)
        yield
    finally:
        libc.fflush(None)
        os.dup2(original, 1)
        os.close(original)

def sha(data):
    return hashlib.sha256(data).hexdigest()

def mask(buttons):
    if buttons in ("", "-"):
        return 0
    result = 0
    for name in buttons.upper().split("+"):
        if name not in BUTTONS:
            raise ValueError(f"Unknown SNES button {name!r}")
        result |= 1 << BUTTONS[name]
    return result

def sequence(spec):
    for segment in spec.split(","):
        text, count = segment.split(":")
        frames = int(count)
        if not 1 <= frames <= 1_000_000:
            raise ValueError("Each input segment needs 1–1,000,000 frames")
        yield mask(text), frames

class Core:
    def __init__(self, library, rom):
        self.path = Path(library).resolve(strict=True)
        self.lib = C.CDLL(str(self.path))
        self.frame = None
        self.geometry = None
        self.pixel = 0 # libretro default: 0RGB1555
        self.held = 0
        self._initialized = self._loaded = False
        self._callbacks = [
            ("retro_set_environment", ENV(self._environment)),
            ("retro_set_video_refresh", VIDEO(self._video)),
            ("retro_set_audio_sample", AUDIO(lambda l, r: None)),
            ("retro_set_audio_sample_batch", BATCH(lambda data, n: n)),
            ("retro_set_input_poll", POLL(lambda: None)),
            ("retro_set_input_state", INPUT(
                lambda port, dev, idx, key: int(
                    port == idx == 0 and dev == 1 and key < 16
                    and bool(self.held & (1 << key))))),
        ]
        for name, cb in self._callbacks:
            self._fn(name, None, type(cb))(cb)
        if self._fn("retro_api_version", U)() != 1:
            raise ValueError("Unsupported libretro API version")
        self._fn("retro_init", None)()
        self._initialized = True
        try:
            info = CoreInfo()
            self._fn("retro_get_system_info", None, C.POINTER(CoreInfo))(C.byref(info))
            self.name = info.name.decode()
            self.version = info.version.decode()
            path = Path(rom).resolve(strict=True)
            self.rom = path.read_bytes()
            self._rom_buf = C.create_string_buffer(self.rom)
            game = GameInfo(os.fsencode(path), None if info.need_fullpath else C.cast(self._rom_buf, PTR),
                            0 if info.need_fullpath else len(self.rom), None)
            if not self._fn("retro_load_game", C.c_bool, C.POINTER(GameInfo))(C.byref(game)):
                raise ValueError("Core did not load the ROM")
            self._loaded = True
            self._fn("retro_set_controller_port_device", None, U, U)(0, 1)
        except Exception:
            self.close()
            raise

    def _fn(self, name, result, *args):
        fn = getattr(self.lib, name)
        fn.restype, fn.argtypes = result, args
        return fn

    def _environment(self, cmd, data):
        if not data:
            return False
        if cmd == 3: # GET_CAN_DUPE
            C.cast(data, C.POINTER(C.c_bool))[0] = True
            return True
        if cmd == 10: # SET_PIXEL_FORMAT
            pixel = C.cast(data, C.POINTER(C.c_int))[0]
            if pixel not in (0, 1, 2):
                return False
            self.pixel = pixel
            return True
        if cmd == 17: # GET_VARIABLE_UPDATE
            C.cast(data, C.POINTER(C.c_bool))[0] = False
            return True
        return False

    def _video(self, data, width, height, pitch):
        if not data or not width or not height: # duplicate frame
            return
        bpp = 4 if self.pixel == 1 else 2
        row = width * bpp
        if pitch < row or width > 2048 or height > 2048:
            return
        pixels = bytearray(C.string_at(data, row * height) if pitch == row else
                          b"".join(C.string_at(data + y*pitch, row) for y in range(height)))
        if self.pixel == 1: # XRGB8888 unused X must not affect equality
            pixels[3 if sys.byteorder == "little" else 0::4] = b"\0" * (width * height)
        elif self.pixel == 0: # XRGB1555 unused top bit
            offset = 1 if sys.byteorder == "little" else 0
            pixels[offset::2] = bytes(b & 127 for b in pixels[offset::2])
        self.frame = bytes(pixels)
        self.geometry = (width, height, self.pixel)

    def step(self, held):
        self.held = held
        self._fn("retro_run", None)()

    def memory(self):
        port = 2 # RETRO_MEMORY_SYSTEM_RAM
        size = self._fn("retro_get_memory_size", SIZE, U)(port)
        base = self._fn("retro_get_memory_data", PTR, U)(port)
        if not base or not size:
            raise ValueError("Core does not expose system RAM")
        return C.string_at(base, size)

    def save(self):
        n = self._fn("retro_serialize_size", SIZE)()
        if not n:
            raise ValueError("Core does not support savestates")
        buf = C.create_string_buffer(n)
        if not self._fn("retro_serialize", C.c_bool, PTR, SIZE)(buf, n):
            raise ValueError("Core could not serialize state")
        return buf.raw

    @property
    def identity(self):
        return {"rom_sha256": sha(self.rom), "core_sha256": sha(self.path.read_bytes()),
                "core": self.name, "core_version": self.version}

    def load(self, state):
        if state.startswith(b"PK\x03\x04"):
            raise ValueError("BizHawk .State is not a libretro state. Load it in the matching BizHawk build; this backend can't import it.")
        n = self._fn("retro_serialize_size", SIZE)()
        if len(state) != n or not self._fn("retro_unserialize", C.c_bool, PTR, SIZE)(
            C.create_string_buffer(state), len(state)
        ):
            raise ValueError("State rejected by the core; use the identical ROM/core build")
        self.frame = self.geometry = None

    def close(self):
        if self._loaded:
            self._fn("retro_unload_game", None)()
            self._loaded = False
        if self._initialized:
            self._fn("retro_deinit", None)()
            self._initialized = False

    def __enter__(self):
        return self

    def __exit__(self, *_):
        self.close()

def region(spec):
    addr, sep, length = spec.partition(":")
    offset = int(addr, 0)
    if 0x7e0000 <= offset <= 0x7fffff:
        offset -= 0x7e0000
    count = int(length, 0) if sep else 1
    if offset < 0 or not 1 <= count <= 131072:
        raise ValueError("Invalid WRAM watch")
    return offset, count

def video_metrics(core, grid):
    if core.frame is None:
        return None
    width, height, pixel = core.geometry
    result = {"width": width, "height": height,
              "pixel_format": pixel, "sha256": sha(core.frame)}
    if grid:
        bpp = 4 if pixel == 1 else 2
        result["grid"] = grid
        result["tiles"] = [
            sha(b"".join(core.frame[(k*width+x0)*bpp:(k*width+x1)*bpp]
                         for k in range(y0,y1)))
            for y0,y1 in ((y*height//grid,(y+1)*height//grid) for y in range(grid))
            for x0,x1 in ((x*width//grid,(x+1)*width//grid) for x in range(grid))
        ]
    return result

def sample(core, watches, frame, grid=0):
    ram = core.memory()
    values = {}
    for start, length in watches:
        if start + length > len(ram):
            raise ValueError(f"Watch at WRAM offset 0x{start:x} exceeds memory")
        values[f"0x{start:05x}+{length}"] = ram[start:start+length].hex()
    return {"frame": frame, "wram_sha256": sha(ram), "watches": values,
            "video": video_metrics(core, grid)}

def run(args):
    watches = [region(x) for x in args.watch]
    groups = list(sequence(args.inputs))
    if not 1 <= sum(count for _, count in groups) <= 1_000_000 or args.every < 0 or not 0 <= args.grid <= 16:
        raise ValueError("Use 1–1,000,000 frames, nonnegative --every and --grid from 0 to 16")
    with core_diagnostics(), Core(args.core, args.rom) as core:
        identity = core.identity
        if args.state:
            raw = args.state.read_bytes()
            if raw.startswith(b"PK\x03\x04"):
                core.load(raw) # emits a specific, actionable error
            sidecar = Path(str(args.state) + ".json")
            if not sidecar.is_file() or json.loads(sidecar.read_text()) != identity:
                raise ValueError("State manifest missing or does not match the ROM and core hashes")
            core.load(raw)
        count = 0
        samples = []
        for held, duration in groups:
            for _ in range(duration):
                core.step(held)
                count += 1
                if args.every and count % args.every == 0:
                    samples.append(sample(core, watches, count, args.grid))
        if not samples or samples[-1]["frame"] != count:
            samples.append(sample(core, watches, count, args.grid))
        if args.save_state:
            sidecar = Path(str(args.save_state) + ".json")
            if args.save_state.exists() or sidecar.exists():
                raise ValueError("Refusing to overwrite the state or its manifest")
            with args.save_state.open("xb") as out:
                out.write(core.save())
            with sidecar.open("x", encoding="utf-8") as out:
                out.write(json.dumps(identity)+"\n")
        return {"identity": identity, "inputs": args.inputs, "samples": samples}

def diff(args):
    left, right = [json.loads(p.read_text()) for p in (args.left, args.right)]
    if left["identity"] != right["identity"] and not args.allow_rom_change:
        raise ValueError("Trace identities differ (use --allow-rom-change for a patched ROM)")
    if left["identity"]["core_sha256"] != right["identity"]["core_sha256"]:
        raise ValueError("Can't compare traces from different core builds")
    a, b = ({s["frame"]:s for s in t["samples"]} for t in (left, right))
    shared = sorted(a.keys() & b.keys())
    if not shared:
        raise ValueError("Trace files have no shared sample frames")
    report = {"shared_frames": len(shared)}
    for key in ("wram_sha256", "video", "watches"):
        def value(s):
            if key != "video":
                return s[key]
            v = s[key]
            return None if v is None else tuple(v[k] for k in ("width","height","pixel_format","sha256"))
        report["first_changed_" + key] = next((f for f in shared if value(a[f]) != value(b[f])), None)
    f = report["first_changed_video"]
    if f is not None:
        left_video, right_video = a[f]["video"], b[f]["video"]
        if left_video and right_video and left_video.get("grid") and all(
           left_video.get(k) == right_video.get(k) for k in ("grid","width","height","pixel_format")):
            n = left_video["grid"]
            report["first_video_change_tiles"] = [
                [i % n, i // n] for i, (x,y) in enumerate(zip(left_video["tiles"],right_video["tiles"])) if x != y
            ]
    report["watch_diffs"] = [
        {"frame": f, "left": a[f]["watches"], "right": b[f]["watches"]}
        for f in shared if a[f]["watches"] != b[f]["watches"]
    ][:args.limit]
    return report

def state_info(args):
    if zipfile.is_zipfile(args.state):
        with zipfile.ZipFile(args.state) as state:
            members = {m.filename:m.file_size for m in state.infolist()}
            if "Core.bin" not in members and "CoreText.txt" not in members:
                raise ValueError("ZIP does not look like a BizHawk state")
            version = None
            if 0 < members.get("BizVersion.txt", 0) < 4096:
                version = state.read("BizVersion.txt").decode("ascii", "replace").strip()
            return {"format": "bizhawk", "version": version,
                    "native_to_this_backend": False, "members": members}
    return {"format": "raw", "size_bytes": args.state.stat().st_size,
            "manifest": Path(str(args.state) + ".json").is_file()}

def main():
    parser = argparse.ArgumentParser(description=__doc__)
    sub = parser.add_subparsers(required=True)
    p = sub.add_parser("run")
    for opt in ("core", "rom"):
        p.add_argument("--"+opt, required=True, type=Path)
    p.add_argument("--state", type=Path)
    p.add_argument("--save-state", type=Path)
    p.add_argument("--inputs", default="-:1", help="e.g. -:60,START:1,RIGHT+B:12")
    p.add_argument("--watch", action="append", default=[], help="WRAM offset or bus address, optional :length")
    p.add_argument("--every", type=int, default=0, help="Sample every N frames (default: final frame only)")
    p.add_argument("--grid", type=int, default=0, help="Video tile grid dimension (0 disables)")
    p.set_defaults(action=run)
    p = sub.add_parser("diff")
    p.add_argument("left", type=Path)
    p.add_argument("right", type=Path)
    p.add_argument("--allow-rom-change", action="store_true")
    p.add_argument("--limit", type=int, default=30)
    p.set_defaults(action=diff)
    p = sub.add_parser("state-info")
    p.add_argument("state", type=Path)
    p.set_defaults(action=state_info)
    args = parser.parse_args()
    try:
        print(json.dumps(args.action(args), indent=2))
    except (KeyError, OSError, ValueError) as exc:
        parser.exit(2, f"error: {exc}\n")

if __name__ == "__main__":
    main()
