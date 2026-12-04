# DKC3: toggleable yellow-banana damage

**Use the original USA (En,Fr) ROM (SHA-1 `D737E90D91DBA8620FD5C2985EB6FF2CDA7F23F9`).** No IPS, patched ROM, or savestate is required. The effect starts off. Turn it on to make yellow banana pickups (including bunches) cause a normal enemy hit. Two Kongs become one without spending a life. With one Kong left, a vulnerable hit costs a life. The native hit sequence, invulnerability, and the original banana pickup are preserved. Turning the effect off affects future pickups only.

## Try it in BizHawk without Twitch

1. Open the **clean** ROM using BizHawk's **BSNES** core.
2. Open **Tools → Lua Console** and open `dkc3_banana_damage.lua`.
3. Check or uncheck **Yellow bananas deal enemy damage**. Close the checkbox window or stop the script to remove its hooks. Press Start rather than waiting for attract mode if you want to play. Reload the script after changing games or cores.

The Lua script is a manual test tool. Do not enable it at the same time as the C# reward.

## Add it to the existing Atrapalhâncias DKC3 mod

The portal already forwards `atrapalhancia/<method>/<user>/<avatar>` over the existing WebSocket; the archived BizHawk fork dispatches it to a public static `Task` method on the hash-selected game DLL. No portal transport change is needed.

- Add both `.cs` files from this directory to the **existing** `DonkeyKongCountry3` mod project and make its `DonkeyKongCountry3` class `partial`. They are additive; do not replace the other effects.
- At the **end** of the existing `OnLoad`, after its frame hooks are assigned, call `InstallBananaDamage(loadedRomSha1)`. In the archived loader, which only opens this game DLL under the exact clean ROM SHA-1, that argument can be `Dkc3BananaDamage.CleanHash`; otherwise obtain the actual hash from the loader. On game/core unload call `UninstallBananaDamage()` from the existing `Dispose` path (or add that override and call the existing base cleanup).
- Build the mod against the BizHawk fork and its `AtrapalhanciasBase`. Deploy using the same hash-keyed game DLL path as the other effects. Use the rebuilt `DonkeyKongCountry3.dll` on the portal side when registering rewards. The new reward key is `bananadamagetoggle`; each redemption flips the state on/off. Don’t start Twitch or deploy the archived mod just to test the effect; the official BizHawk Lua path above needs neither.

This repository archives the old DKC3 game **binary**, not its current mod source or a live deployment. The two C# files compile against the archived BizHawk and Atrapalhâncias assemblies when included in the DKC3 class; live reward deployment was not tested.

## How the effect works

Execute hooks see the three **yellow pickup** paths, not just changes in the banana counter. They are installed only while enabled. The callback writes the active Kong and interaction `$23` to the existing WRAM interaction queue; it never writes cartridge ROM. The original game performs the hit, including switching leaders and applying invulnerability. It skips invulnerable or locked Kong states and will not overwrite an equal/higher-priority queued interaction. No hooks on green bonus bananas or other collectibles.

[DKC3 pickup and interaction disassembly](https://github.com/blueimp78/dkc3-disassembly/blob/main/bank_B8.asm#L2304-L2365) · [BizHawk 2.9.1 BSNES execute callbacks](https://github.com/TASEmulators/BizHawk/blob/2.9.1/src/BizHawk.Emulation.Cores/Consoles/Nintendo/BSNES/BsnesCore.cs#L339-L344)

Verified with instrumented Snes9x/libretro using the same Lua handler: a bunch in Doorstop Dash and a static yellow banana in Lakeside Limbo each entered the native `$23` handler. Off kept both Kongs and all five lives; on kept five lives and transferred control to the second Kong. With one Kong in the test fixture, the hit took exactly one life. Invulnerability prevented the injected hit. This replay checks the game logic, not the live BizHawk GUI or Twitch service.

To reproduce the headless test (on a separate checkout of the pinned Snes9x commit):

```sh
python3 -m pip install lupa
python3 headless-cli/bizhawk/add_snes9x_probe.py ./snes9x
make -C snes9x/libretro -j4
PYTHONPATH=headless-cli python3 headless-cli/bizhawk/verify_toggle.py \
  ./snes9x/libretro/snes9x_libretro.so "$ROM" headless-cli/bizhawk/dkc3_banana_damage.lua
```

The Lakeside fixture changes only the attract-demo selector in a temporary copy. Neither the input ROM nor any installed emulator is modified.
