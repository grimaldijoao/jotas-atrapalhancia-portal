#!/usr/bin/env python3
"""Generate the opt-in DKC3 (USA, En/Fr) fatal banana pickup IPS patch."""
import argparse
import hashlib
from pathlib import Path

ROM_SHA256 = "2277a2d8dddb01fe5cb0ae9a0fa225d42b3a11adccaeafa18e3c339b3794a32b"
CAVE = 0xFE9000
SPRITE_WRAPPER = CAVE + 0x10
FATAL_HELPER = CAVE + 0x20

def offset(addr):
    # Headerless HiROM: all the chosen addresses are cartridge ROM aliases.
    return addr & 0x3FFFFF

def long(op, addr):
    return bytes([op]) + addr.to_bytes(3, "little")

def records(rom):
    if len(rom) != 0x400000 or hashlib.sha256(rom).hexdigest() != ROM_SHA256:
        raise ValueError("Expected the exact headerless DKC3 (USA, En/Fr) backup")
    # B7:EC9B: replay overwritten CLD; SEP #$10; LDA #$003C.
    static_wrapper = (b"\xd8" + long(0x22, FATAL_HELPER)
                      + bytes.fromhex("e2 10 a9 3c 00 6b"))
    # Sprite yellow bananas/bunches originally call the HUD via JSL.
    # Preserve its original calling convention by tail-jumping back to it.
    sprite_wrapper = long(0x22, FATAL_HELPER) + long(0x5c, 0xB7E4A8)
    # PHP; PHA; LDA.l active_kong; BEQ restore;
    # LDA.l game_state; AND #$2001; BNE restore;
    # LDA #$002C; JSL queue_player_interaction; PLA; PLP; RTL.
    # A is 16-bit at all hook sites, decimal is clear; X/Y are not touched
    # by the interaction-2C queue path. Status flags and A are restored.
    helper = bytes.fromhex(
        "08 48 af f9 04 7e f0 10 af af 05 7e 29 01 20 d0 07"
        " a9 2c 00 22 69 80 b8 68 28 6b")
    replacement = [
        (0xB7EC9B, bytes.fromhex("d8 e2 10 a9 3c 00"), long(0x22, CAVE) + b"\xea\xea"),
        (0xBBCFFF, long(0x22, 0xB7E4A8), long(0x22, SPRITE_WRAPPER)),
        (0xBBD03F, long(0x22, 0xB7E4A8), long(0x22, SPRITE_WRAPPER)),
    ]
    code = static_wrapper.ljust(0x10, b"\0") + sprite_wrapper.ljust(0x10, b"\0") + helper
    replacement.append((CAVE, bytes(len(code)), code))
    result = bytearray(rom)
    for address, expected, payload in replacement:
        start = offset(address)
        if rom[start:start + len(expected)] != expected:
            raise ValueError(f"Unexpected original bytes at ${address:06x}")
        result[start:start+len(payload)] = payload
        yield start,payload
    # Fix the mirrored HiROM header/checksum; the checksum fields always
    # contribute 0x01fe because they're 16-bit complements.
    check_at = 0xffdc
    checksum = (sum(result) - sum(result[check_at:check_at+4]) + 0x1fe) & 0xffff
    yield check_at, (checksum ^ 0xffff).to_bytes(2,"little") + checksum.to_bytes(2,"little")

def make_ips(rom):
    data = bytearray(b"PATCH")
    for position, replacement in sorted(records(rom)):
        data += position.to_bytes(3,"big") + len(replacement).to_bytes(2,"big") + replacement
    return bytes(data + b"EOF")

def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument("rom",type=Path)
    parser.add_argument("output",type=Path,help="New IPS filename; the source ROM stays untouched")
    args=parser.parse_args()
    try:
        if args.output.resolve()==args.rom.resolve():
            raise ValueError("Choose a separate IPS output path")
        patch=make_ips(args.rom.read_bytes())
        with args.output.open("xb") as out:
            out.write(patch)
    except (ValueError,OSError) as exc:
        parser.exit(2,f"error: {exc}\n")

if __name__=="__main__":
    main()
