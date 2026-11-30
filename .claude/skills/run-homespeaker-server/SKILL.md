---
name: run-homespeaker-server
description: Run, build, launch, smoke-test, or screenshot the HomeSpeaker server (HomeSpeaker.Server2) locally. Use when asked to run the server, start the app, verify a change against the running server, hit the REST API, or capture the web UI.
---

# Run HomeSpeaker.Server2 locally

HomeSpeaker.Server2 is an ASP.NET Core (net10.0) Blazor Server app + REST API
that normally runs on a Raspberry Pi in Docker. It runs fine on Linux (the dev
box is Fedora) and macOS for development: the web UI and every REST/database
feature work; audio playback only works where `sox`/`cvlc` are installed (see
Gotchas). All paths below are relative to the repo root (or worktree root).

## Prerequisites

- .NET SDK 10.0.1xx (`global.json` pins 10.0.103, rollForward latestFeature;
  verified with 10.0.115 from Fedora's `dotnet-sdk-10.0` package and 10.0.107
  from Homebrew).
- `python3`, `jq`, `curl` — present on stock macOS; on Fedora
  `sudo dnf install jq` if it's missing. The port check uses `lsof`, else `ss`.
- No media files or config needed: `appsettings.json` defaults point at the
  repo-relative `HomeSpeaker.Server2/HomeSpeakerMedia/` folder and
  `HomeSpeaker.db` (both gitignored). The smoke script synthesizes a test
  MP3 itself — no ffmpeg required.

## Run (agent path) — smoke script

```bash
bash .claude/skills/run-homespeaker-server/smoke.sh
```

Starts the server on port 5280, runs 9 REST assertions (health, library
scan picks up the generated MP3, player status, queue, playlist
add/list/delete, radio stream create/delete), then shuts the server down.
Exit 0 = all passed. Server log: `$TMPDIR/homespeaker-smoke/server.log`
(`/tmp/homespeaker-smoke/` on Linux, where `TMPDIR` is usually unset).

Flags:

- `--keep` — leave the server running after the checks so you can iterate
  against `http://localhost:5280` (it prints the kill command, scoped to this
  checkout so other worktrees' servers survive).
- `--screenshot` — also capture the web UI to
  `$TMPDIR/homespeaker-smoke/ui.png` with a headless Chromium-family browser:
  on macOS Edge, Chrome or Chromium from `/Applications`; on Linux the first of
  `google-chrome`, `chromium`, `chromium-browser`, `microsoft-edge` on `PATH`.

Useful endpoints once running (all verified):

```bash
curl -s http://localhost:5280/health
curl -s http://localhost:5280/api/homespeaker/songs
curl -s http://localhost:5280/api/homespeaker/player/status
curl -s http://localhost:5280/api/homespeaker/playlists
curl -s http://localhost:5280/api/homespeaker/radio
```

Full API list: `HomeSpeaker.Server2/Docs/REST-API.md`.

## Build only

```bash
dotnet build HomeSpeaker.Server2/HomeSpeaker.Server2.csproj
```

Debug builds have `TreatWarningsAsErrors=true` — new warnings fail the build.

## Run (human path)

```bash
dotnet run --project HomeSpeaker.Server2 --launch-profile http
```

Binds `http://0.0.0.0:5280` (from `Properties/launchSettings.json`), applies
EF migrations to the SQLite db on startup, scans the media folder. Open
http://localhost:5280 in a browser. Ctrl-C to stop.

## Screenshot the UI headlessly

```bash
# Linux (Fedora: google-chrome or microsoft-edge; chromium works the same)
google-chrome --headless --disable-gpu --window-size=1280,900 \
  --virtual-time-budget=8000 --screenshot=/tmp/hs-ui.png http://localhost:5280/

# macOS
"/Applications/Microsoft Edge.app/Contents/MacOS/Microsoft Edge" \
  --headless --disable-gpu --window-size=1280,900 \
  --virtual-time-budget=8000 --screenshot=/tmp/hs-ui.png http://localhost:5280/
```

## Gotchas

- **Playback endpoints 500 without sox/VLC.** On macOS (and on Linux
  without `sox` and `vlc` installed), `POST .../songs/{id}/play` returns
  `Failed to play song: An error occurred trying to start process 'play'` —
  the Linux player shells out to sox (`play`) and VLC (`cvlc`). Everything
  else (library, queue, playlists, radio CRUD, volume reads) works; volume
  reads fall back to 50 when `amixer` is missing. Don't "fix" this locally —
  test playback on the Pi.
- **`pkill -f HomeSpeaker.Server2.dll` does NOT kill the server.** On Linux
  and macOS `dotnet run` launches an apphost binary whose command line is
  `<repo>/HomeSpeaker.Server2/bin/Debug/net10.0/HomeSpeaker.Server2` (no
  `.dll`). Use `pkill -f "$PWD/HomeSpeaker.Server2/bin/Debug/"` from the repo
  root; a bare `bin/Debug/net.*HomeSpeaker.Server2` pattern also kills other
  worktrees' servers.
- **Headless screenshots: use `--virtual-time-budget`, not `--timeout`.**
  A wall-clock `--timeout` waits long enough for the Blazor SignalR circuit
  to reconnect and captures a blank main pane mid-re-render. Even with
  virtual time, the main pane content varies (SSR frame vs hydrated frame);
  the sidebar/nav rendering proves the UI serves. Assert functionality via
  the REST checks, not pixels.
- **The library only scans `*.mp3`** (`IFileSource.cs`). `.m4a`/`.flac`
  files in the media folder are invisible. The smoke script synthesizes a
  valid MP3 with pure Python (silent MPEG-1 Layer III frames + ID3v1 tag),
  so ffmpeg isn't needed (it creates the media folder in a fresh worktree).
- **OTEL/Seq exporter errors in the log are noise** — appsettings points at
  `localhost:4317`; no collector runs locally. The app is unaffected.

## Troubleshooting

- `Port 5280 is already in use` (from smoke.sh) — a previous server is
  still up: `pkill -f "$PWD/HomeSpeaker.Server2/bin/Debug/"`, wait 2s, rerun.
  If another worktree's server holds the port, stop that one or wait.
- `smoke.sh: $'\r': command not found` — the script has CRLF line endings
  (a checkout made before `.gitattributes` forced LF for `*.sh`). Fix with
  `sed -i 's/\r$//' .claude/skills/run-homespeaker-server/smoke.sh` (on
  macOS, `sed -i ''`).
- Health check hangs >60s on first run — NuGet restore on a cold cache;
  check `$TMPDIR/homespeaker-smoke/server.log` for restore progress.
