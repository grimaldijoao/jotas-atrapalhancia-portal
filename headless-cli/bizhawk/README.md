# DKC3: toggleable yellow-banana damage

**Use the original USA (En,Fr) ROM (SHA-1 `D737E90D91DBA8620FD5C2985EB6FF2CDA7F23F9`).** No IPS, patched ROM, or savestate is required. The effect starts off. Turn it on to make an increase in the banana counter cause a normal enemy hit. This is the original Atrapalhâncias RAM-watching pattern, not an instruction hook. Two Kongs become one without spending a life. With one Kong left, a vulnerable hit costs a life. The native hit sequence, invulnerability, and the original banana pickup are preserved. Turning the effect off affects future pickups only.

## Native module (recommended)

See the [native .ATRAPALHANCIA package](native/README.md) for the compiled
module's installation roles, test and reproducible build. It does not need Lua.

## Optional Lua prototype

1. Open the **clean** ROM in BizHawk. The script needs normal frame ticks and writable 128 KiB SNES WRAM, not a specific core.
2. Open **Tools → Lua Console** and open `dkc3_banana_damage.lua`.
3. Check or uncheck **Banana gains deal enemy damage**. Close the checkbox window or stop the script to turn it off. Press Start rather than waiting for attract mode if you want to play. Reload the script after changing games or cores.

The Lua script is a manual test tool. Do not enable it at the same time as the C# reward.

## Add it to the existing Atrapalhâncias DKC3 mod

The portal already forwards `atrapalhancia/<method>/<user>/<avatar>` over the existing WebSocket; the archived BizHawk fork dispatches it to a public static `Task` method on the hash-selected game DLL. No portal transport change is needed.

- Add both `.cs` files from this directory to the **existing** `DonkeyKongCountry3` mod project and make its `DonkeyKongCountry3` class `partial`. They are additive; do not replace the other effects.
- At the **end** of the existing `OnLoad`, after its frame hooks are assigned, call `InstallBananaDamage(loadedRomSha1)`. In the archived loader, which only opens this game DLL under the exact clean ROM SHA-1, that argument can be `Dkc3BananaDamage.CleanHash`; otherwise obtain the actual hash from the loader. On game/core unload call `UninstallBananaDamage()` from the existing `Dispose` path (or add that override and call the existing base cleanup). If the fork exposes a savestate-load callback, call `ResetBananaDamageAfterStateLoad()` from it on the emulation thread. Lua already handles that event; C# always resets on a frame discontinuity.
- Build the mod against the BizHawk fork and its `AtrapalhanciasBase`. Deploy using the same hash-keyed game DLL path as the other effects. Use the rebuilt `DonkeyKongCountry3.dll` on the portal side when registering rewards. The new reward key is `bananadamagetoggle`; each redemption flips the state on/off. Don’t start Twitch or deploy the archived mod just to test the effect; the official BizHawk Lua path above needs neither.

This repository archives the old DKC3 game **binary**, not its current mod source or a live deployment. The two C# files compile against the archived BizHawk and Atrapalhâncias assemblies when included in the DKC3 class; live reward deployment was not tested.

## How the effect works

Once per frame, the watcher reads the BCD counter at `$7E:05D3` through BizHawk's memory-domain API. When it increases, it writes the active Kong and interaction `$23` to the game's existing WRAM queue for the next game update. No cartridge ROM writes, CPU callbacks, framebuffer reads, or core-specific hooks.

The first frame after enabling, a level transition, or a frame discontinuity takes a new baseline. The watcher skips invulnerability and existing equal/higher-priority interactions, and treats multiple pickups in one frame as one gain. A 99-to-0 style rollover counts if an extra life is observed in that frame. This is not a pickup detector: other in-level awards that increase the same byte can also trigger it, and a gain is observed at the next frame boundary.

See [the native enemy-hit interaction](https://github.com/blueimp78/dkc3-disassembly/blob/main/bank_B8.asm#L2304-L2365) and [BizHawk's shared Waterbox memory domains](https://github.com/TASEmulators/BizHawk/blob/2.9.1/src/BizHawk.Emulation.Cores/Waterbox/WaterboxCore.cs#L66-L80).

## Reproduce the headless test

Use the stock Snes9x/libretro build from the [headless CLI setup](../README.md) without any trace/execute patch:

```sh
python3 -m pip install lupa
PYTHONPATH=headless-cli python3 headless-cli/bizhawk/verify_toggle.py "$CORE" "$ROM"
```

The verifier runs the very same Lua watcher on real game frames and checks the off, two-Kong, one-Kong, and invulnerable cases. The Lakeside fixture changes only the attract-demo selector in a temporary test copy. The input ROM is untouched. This verifies the game behavior through the frame/WRAM interface, not a live Twitch deployment or every BizHawk core.
