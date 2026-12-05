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
