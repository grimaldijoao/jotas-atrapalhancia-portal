# Local testing

Run `./run-local.sh` from the checkout. This starts the real portal in a
loopback-only development mode without Firebase or Twitch credentials, the
SQLite database, or live Twitch rewards. Press Ctrl+C to stop.

- HTTP: `http://127.0.0.1:18000`. GET `/health` reports local mode.
- WebSocket: `ws://127.0.0.1:15000`. Request a game socket with
  `GET /request-socket/<id>` and connect to `/channel/<id>`.
- GET `/hash/<ROM SHA-1>` and `/atrapalhancia/<module name>` use the existing
  module lookup and download handlers. Twitch auth, registration, webhooks,
  and credentialed game connection are not enabled in this mode.

The normal launch path remains unchanged and needs the existing Firebase and
Twitch credentials. Do not commit credentials or your local game binaries.

## Launch DKC3 from a BizHawk save

This uses the archived modified **BizHawk 2.9.1** and the native DKC3
module. It opens the clean ROM, loads the supplied BizHawk state, and enables
the same `bananadamagetoggle` reward via the launcher tool. No game patch,
Lua script, credentials or Twitch connection is needed. The rootless Podman
container has no network access during play.

Once per machine (also rebuilds the small C# launch tool after source changes). The Bazzite setup uses Podman, .NET 8, Python 3.11+, curl and GCC:

```sh
./launch-dkc3.sh --prepare
```

Launch a state from the desktop session (XWayland and Podman are required):

```sh
./launch-dkc3.sh --rom "$ROM" --state "$STATE" --level 0x25 --effect banana-damage
```

- `--rom`: local clean DKC3 USA (En,Fr) backup.
- `--state`: a compatible BizHawk 2.9.1 state. RetroArch and raw libretro
  states are not interchangeable. If needed, use `--core` to match the
  BizHawk core that wrote the state.
- `--level 0x25`: verify Lakeside Limbo in WRAM before turning on the effect.
  Omit this flag if the expected stage varies. `--effect off` provides a control.
- `--module`: alternative local path to the compiled DKC3 module. The default
  is the existing, Git-ignored `Atrapalhancias/DonkeyKongCountry3.dll`.
- `--result`: a new file where the tool records `READY` or `ERROR`, the level
  ID, and the effect state. The default is a per-run file in the test runtime.
- `--headless`: use a private virtual display and stop after `READY` or an
  error. No desktop window opens.
- `--from-reset --enter-level --level 0x25 --capture "$NEW_STATE"`: build the
  Lakeside Limbo test fixture from the clean ROM. The capture tool starts a
  new local game, uses the documented map-node coordinates and the game's
  own map transitions, then verifies the level and both Kongs in WRAM.
  Use an unused `.State` filename. Do not commit the generated state or ROM.

For example:

```sh
./launch-dkc3.sh --headless --from-reset --rom "$ROM" --enter-level   --level 0x25 --capture "$HOME/.local/share/jotas-portal/dkc3-lakeside-limbo.State" --effect off
```

The bundled historical `old/dkc3initial.State` starts on the map and can
require a different Waterbox core build even though its version label says
2.9.1. Capturing anew avoids that state-hash mismatch.

Close BizHawk to end the test. The ROM, input state, and module are mounted
read-only, and normal portal launch options are unchanged.
