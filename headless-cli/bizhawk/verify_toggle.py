"""Exercise the BizHawk Lua watcher against synthetic edge cases and stock libretro."""
import argparse
import ctypes as C
import hashlib
import tempfile
from pathlib import Path

from lupa import LuaRuntime
from snes_cli import Core, core_diagnostics


def unit_cases(effect):
    active = 0x0878
    ram = {0x04F9: active, active + 0x38: 2, 0x05D5: 5}
    watcher = effect.new(lambda addr: ram.get(addr, 0), ram.__setitem__)
    tick = watcher.tick
    ram[0x05D3] = 0x08
    assert not tick(1, False)
    ram[0x05D3] = 0x09
    assert not tick(2, True)  # enabling only takes a baseline
    ram[0x05D3] = 0x10
    assert tick(3, True) and ram[0x17C6] == 0x23 and ram[0x17C8] == active
    ram[0x17C6] = 0
    assert not tick(4, True)  # no double-fire
    ram[0x05D3] = 0x12
    ram[active + 0x3A] = 0x0100
    assert not tick(5, True)  # invulnerable; do not defer the hit
    ram[active + 0x3A] = 0
    assert not tick(6, True)
    ram[0x00C0] = 0x46
    ram[0x05D3] = 0x50
    assert not tick(7, True)  # level change
    ram[0x05D3] = 0x90
    assert not tick(4, True)  # rewind/nonconsecutive frame
    watcher.reset()
    ram[0x05D3] = 0x99
    assert not tick(5, True)  # explicitly loaded state
    ram[0x05D3] = 0x00
    ram[0x05D5] = 6
    assert tick(6, True)  # 99→00 accompanied by an extra life
    ram[0x17C6] = 0x2C
    ram[0x05D3] = 0x01
    assert not tick(7, True) and ram[0x17C6] == 0x2C
    ram[0x17C6] = 0
    ram[0x05D3] = 0x15
    assert not tick(8, False) and ram[0x17C6] == 0
    assert not tick(9, True)  # no damage from gains while off
    print("PASS: BCD rollover, toggle, immunities, duplicate samples, level changes and rewind")


def replay(core_path, rom_path, effect, stage, mode):
    with core_diagnostics(), Core(core_path, rom_path) as core:
        base = core._fn("retro_get_memory_data", C.c_void_p, C.c_uint)(2)
        ram = (C.c_uint8 * 0x20000).from_address(base)

        def read(addr):
            return ram[addr] + 256 * ram[addr + 1]

        def write(addr, value):
            ram[addr], ram[addr + 1] = value & 255, value >> 8

        def snapshot():
            active = read(0x04F9)
            return (read(0x05D3), read(0x05D5), read(0x05AF), active, read(active + 0x38))

        watch = effect.new(read, write)
        previous, first, before_hit, queued = None, None, None, []
        for frame in range(1, 5100):
            core.step(0)
            current = snapshot()
            eligible = read(0x00C0) == stage and current[3] in (0x0878, 0x08E6)
            if first is None and eligible and previous and current[0] > previous[0] and current[2] & 0x4000:
                first, before_hit = frame, current
                if mode == 'single':
                    write(0x05AF, current[2] & ~0x4000)  # one-Kong fixture
                if mode == 'invulnerable':
                    write(current[3] + 0x3A, read(current[3] + 0x3A) | 0x0100)
            # Turn it off immediately after the first observed pickup to isolate the hit.
            if watch.tick(frame, eligible and mode != 'off' and (first is None or frame == first)):
                queued.append(frame)
                assert read(0x17C6) == 0x23
            if first is not None and frame == first + 120:
                return first, before_hit, snapshot(), queued
            previous = current
    raise AssertionError(f"No banana found in stage {stage}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("core", type=Path)
    parser.add_argument("rom", type=Path)
    args = parser.parse_args()
    effect = LuaRuntime().execute(Path(__file__).with_name("dkc3_banana_damage.lua").read_text())
    unit_cases(effect)
    original = args.rom.read_bytes()
    assert hashlib.sha256(original).hexdigest() == "2277a2d8dddb01fe5cb0ae9a0fa225d42b3a11adccaeafa18e3c339b3794a32b"
    with tempfile.TemporaryDirectory() as workspace:
        for stage in (0x28, 0x25):
            rom = Path(workspace) / "DKC3.sfc"
            image = bytearray(original)
            if stage == 0x25:
                image[0x3E8406:0x3E8426] = bytes.fromhex("be88") * 16  # choose Lakeside attract replay
            rom.write_bytes(image)
            off, on, single, protected = (
                replay(args.core, rom, effect, stage, mode)
                for mode in ("off", "on", "single", "invulnerable")
            )
            assert all(run[:2] == off[:2] for run in (on, single, protected))
            assert off[2][1] == 5 and off[2][2] & 0x4000 and not off[3], off
            assert on[3] == [on[0]] and on[2][1] == 5 and not (on[2][2] & 0x4000) and on[2][3] != on[1][3], on
            assert single[3] == [single[0]] and single[2][1] == 4 and single[2][2] & 0x2000, single
            assert protected[2][1] == 5 and protected[2][2] & 0x4000 and not protected[3], protected
            print(f"PASS: stage ${stage:02X}, pickup frame {on[0]}, both Kongs: 5 lives, last Kong: 4, off and invulnerable: no hit")


if __name__ == "__main__":
    main()
