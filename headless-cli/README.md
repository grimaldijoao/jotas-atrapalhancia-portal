# Headless SNES CLI

A local, windowless test bench for SNES ROM changes. Python 3.10+ and a
**trusted local libretro SNES core** are the only runtime requirements. The
first backend uses Snes9x/libretro. This is separate from the portal's Twitch
services; it does not start those services or access production data.

## Build the tested core (Linux)

```sh
git clone https://github.com/libretro/snes9x.git
git -C snes9x checkout 204ea1c0b851f960cbf223075eb1c25641cb483c
make -C snes9x/libretro -j4
export CORE="$PWD/snes9x/libretro/snes9x_libretro.so"
export ROM="/absolute/path/to/your/DKC3.sfc"
```

A different core binary can be supplied with `--core`, but replays and
savestates are tied to the exact ROM and core hashes. Windows/macOS hosts need
a corresponding native library; this pass was tested on Linux.

## Run, branch from a state, compare

```sh
python3 headless-cli/snes_cli.py run --core "$CORE" --rom "$ROM" \
  --inputs=-:900 --save-state /tmp/checkpoint.state > /tmp/checkpoint.json

python3 headless-cli/snes_cli.py run --core "$CORE" --rom "$ROM" \
  --state /tmp/checkpoint.state --inputs=-:12 --every 1 --watch 0x7e05d3:4 \
  --grid 4 > /tmp/idle.json

python3 headless-cli/snes_cli.py run --core "$CORE" --rom "$ROM" \
  --state /tmp/checkpoint.state --inputs=B:1,-:11 --every 1 --watch 0x7e05d3:4 \
  --grid 4 > /tmp/jump.json

python3 headless-cli/snes_cli.py diff /tmp/idle.json /tmp/jump.json
```

Timing in those examples illustrates the CLI syntax, not a route to a DKC3
level. Use `--inputs RIGHT+B:60,-:10` syntax for directional input. State
manifests prevent accidentally restoring a state on a different ROM or
core. Use `--allow-rom-change` to compare two traces booted separately with
a vanilla vs. patched ROM. `--watch` accepts WRAM offsets or SNES addresses
in banks $7E–$7F.

Output is JSON: frame numbers, WRAM hashes, watched bytes, and framebuffer
hashes. Optional `--grid` computes fingerprints of tiles, and `diff` gives
zero-based [column, row] coordinates of the changed tiles at the first
differing video frame. No image files or window are needed. This backend
does not expose VRAM, OAM, or CGRAM yet.

`state-info old/dkc3initial.State` recognizes the repository's BizHawk
2.9.1 container, **but the CLI cannot load BizHawk/Waterbox savestates**.
Generate new headless checkpoints with `--save-state` or keep using the
matching BizHawk core to open the original state.

## Atrapalhância: toggle normal yellow-banana damage in BizHawk

Use the clean ROM and follow the [BizHawk setup and reward integration](bizhawk/README.md).
Banana-count gains queue the same damage interaction as an enemy. The effect
starts off and can be turned on or off while the game is running. It uses
only per-frame WRAM reads/writes, not a core-specific instruction hook.

## Historical prototype: fatal yellow-banana IPS

This always-on prototype is **not** the recommended Atrapalhância. Keep it
separate from the clean ROM used for the toggle.

```sh
python3 headless-cli/banana_damage.py "$ROM" /tmp/dkc3-banana-damage.ips
```

Apply the IPS to a *copy* of the exact USA (En/Fr), unheadered ROM with an IPS
patcher, then load that copy in BizHawk or in the CLI. The source ROM is never
modified. The patch generator rejects other ROM revisions. The effect is on
while using the patched ROM; this is not a Twitch reward or a portal registration.

Yellow single bananas (level tiles and spawned sprites) and yellow bunches
queue native fatal interaction $2C at pickup, preserving the original pickup
and HUD behavior. Even if both Kongs are present, it uses the game's normal
fatal animation, life decrement, and level exit, not ordinary one-Kong damage.
Green bonus bananas, Banana Birds, and other collectibles are unchanged.
The patch does not restart an in-progress death or level exit.

Primary disassembly:
[static pickup](https://github.com/blueimp78/dkc3-disassembly/blob/main/bank_B7.asm#L12483-L12501),
[sprites and bunches](https://github.com/blueimp78/dkc3-disassembly/blob/main/bank_BB.asm#L9726-L9793),
[native fatal interaction](https://github.com/blueimp78/dkc3-disassembly/blob/main/bank_B8.asm#L686-L707).
ROM mappings and overwritten bytes are asserted by the patch generator.
No ROM, savestate, third-party emulator binary, or original game assets are
distributed here.

## Verify locally

```sh
python3 -m unittest discover -s headless-cli/tests -v
python3 headless-cli/verify_dkc3.py --core "$CORE" --rom "$ROM"
python3 headless-cli/verify_dkc3.py --core "$CORE" --rom "$ROM" --lakeside
```

Both replays execute genuine game pickups with the same initial input.
The second selects an existing Lakeside Limbo attract-mode script in temporary
test copies only; that selector is not part of the IPS. The assertions check
that the vanilla and patched copies meet the same pickup from the same
preceding state, that vanilla does not lose a life, and that the patched copy
enters Kong state $20 and loses exactly one life. The scripts emit only metrics.
