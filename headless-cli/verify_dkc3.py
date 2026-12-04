#!/usr/bin/env python3
"""Replay DKC3's built-in attract demo on clean and temporarily patched ROMs."""
import argparse
import json
from pathlib import Path
import tempfile

from banana_damage import records
from snes_cli import Core, core_diagnostics, sha

def u16(ram, address):
    return int.from_bytes(ram[address:address+2], "little")

def step(core):
    core.step(0)
    ram = core.memory()
    active = u16(ram, 0x04F9)
    return {"level": u16(ram, 0x00C0), "bananas_bcd": f"{u16(ram, 0x05D3):02x}",
            "lives": u16(ram, 0x05D5), "active_kong": active,
            "kong_state": u16(ram, active+0x38) if active else None,
            "pending_interaction": u16(ram, 0x17C6), "wram_sha256": sha(ram),
            "video_sha256": sha(core.frame) if core.frame else None}

def case(core_path, path, max_frames, target_level):
    first = None
    previous = None
    window = []
    with core_diagnostics(), Core(core_path, path) as core:
        for n in range(1, max_frames+1):
            current = step(core)
            if previous and not first and (target_level is None or current["level"] == target_level) and (
                current["level"] == previous["level"] and current["active_kong"]
                and 0 < previous["lives"] < 100 and current["bananas_bcd"] != previous["bananas_bcd"]
            ):
                first = n
                window.append({"frame": n-1, **previous})
            if first is not None:
                window.append({"frame": n, **current})
                if n >= first+4:
                    return window
            previous = current
    raise RuntimeError(f"No banana pickup found within {max_frames} frames")

def verify(args):
    rom = args.rom.read_bytes()
    patch = list(records(rom)) # validates exact original ROM
    clean, modded = bytearray(rom), bytearray(rom)
    for offset, payload in patch:
        modded[offset:offset+len(payload)] = payload
    if args.lakeside:
        table=0x3E8406
        if clean[table:table+6] != bytes.fromhex("2884bf84d284") or clean[
            table+0x0E*2:table+0x0F*2
        ] != bytes.fromhex("be88"):
            raise ValueError("Unexpected attract-demo table")
        # Test fixture only: point attract mode at the existing Lakeside demo.
        clean[table:table+32] = modded[table:table+32] = bytes.fromhex("be88")*16
    with tempfile.TemporaryDirectory(prefix="dkc3-replay-") as directory:
        private = Path(directory)
        # Keep the same basename in separate directories so filename-based
        # core rules cannot affect one run but not the other.
        for key, data in (("vanilla", clean), ("patched", modded)):
            p = private/key
            p.mkdir()
            (p/"dkc3.sfc").write_bytes(data)
        target = 0x25 if args.lakeside else None
        vanilla, patched = [case(args.core, private/key/"dkc3.sfc", 5000, target)
                            for key in ("vanilla", "patched")]
    before, pickup = vanilla[:2]
    if before != patched[0] or pickup["frame"] != patched[1]["frame"] or (
        pickup["bananas_bcd"] != patched[1]["bananas_bcd"]
    ):
        raise RuntimeError("Baseline and patched replay diverged before the same pickup")
    if any(row["lives"] != before["lives"] for row in vanilla):
        raise RuntimeError("Unexpected damage in baseline replay")
    fatal = [row for row in patched[1:] if row["kong_state"] == 0x20
             and row["lives"] == before["lives"]-1]
    if not fatal:
        raise RuntimeError(f"Patched replay did not enter native death: {patched}")
    if any(row["lives"] < before["lives"]-1 for row in patched):
        raise RuntimeError("Patched replay lost more than one life")
    return {
        "case": "Lakeside Limbo demo fixture" if args.lakeside else "Unmodified attract sequence",
        "pickup_frame": pickup["frame"], "death_frame": fatal[0]["frame"],
        "level": f"0x{pickup['level']:02x}",
        "banana_count_before_bcd": before["bananas_bcd"],
        "banana_count_after_bcd": pickup["bananas_bcd"],
        "lives_before": before["lives"],
        "lives_after_vanilla": vanilla[-1]["lives"],
        "lives_after_patch": patched[-1]["lives"],
        "vanilla": vanilla, "patched": patched,
    }

def main():
    p=argparse.ArgumentParser(description=__doc__)
    p.add_argument("--core",required=True,type=Path)
    p.add_argument("--rom",required=True,type=Path)
    p.add_argument("--lakeside",action="store_true")
    try:
        print(json.dumps(verify(p.parse_args()),indent=2))
    except (OSError, ValueError, RuntimeError) as e:
        p.exit(1,f"error: {e}\n")

if __name__=="__main__":
    main()
