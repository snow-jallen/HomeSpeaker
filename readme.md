# HomeSpeaker

A self-hosted music player for a Raspberry Pi. Put one in the kitchen, one upstairs, and so on. Each Pi runs its own independent copy (there is no central server) and gives you:

- a web UI (phone, laptop or a touchscreen on the Pi) for your MP3s, playlists, internet radio and YouTube audio
- playback through the Pi's own audio output
- an AirPlay receiver, so the Pi shows up as a speaker in the iOS and macOS audio menus
- an ambient photo slideshow and clock for a wall-mounted touchscreen
- optional extras: blood sugar (Nightscout), room temperatures (Govee), a weather forecast and daily habit "anchors"
- an iPhone and Apple Watch app (`HomeSpeakerMobile/`) that can discover speakers on your network

HomeSpeaker is licensed under the MIT license (see `LICENSE`).

## What you need

- A Raspberry Pi 4 or 5 with 2 GB of RAM or more, running Raspberry Pi OS (Bookworm) or another Debian or Ubuntu with systemd
- Docker with the Compose plugin, version 2.24 or newer (`docker compose version`)
- Speakers: a USB DAC, or the 3.5 mm headphone jack. HomeSpeaker picks the output automatically: USB audio first, then the headphone jack, then built-in or HDMI. Override it with `ALSA_CARD` (uncomment it in the compose file).
- Optional: a 1024x600 touchscreen. It is detected as a kiosk automatically.
- Install for the Pi's first user (uid 1000, the user you made when setting up the Pi). The container runs as uid 1000, so with another user it may not be able to write the music folder or play through that user's PulseAudio; the installer warns when the uid differs.

Only one HomeSpeaker can run per host (the containers have fixed names).

## Install

On the Pi:

```bash
curl -fsSL https://raw.githubusercontent.com/snow-jallen/homespeaker/master/install/install.sh | sudo bash
```

The installer asks whether to enable the AirPlay receiver and whether to set up a full-screen Chromium kiosk. It then:

- creates `/opt/homespeaker` with the compose file, a `.env`, and `homespeaker.env` for optional settings and API keys (a commented-out template, readable only by you, mode 600)
- creates your `music` folder (in the home directory of the user who ran `sudo`)
- starts the containers and waits for the health check
- advertises the speaker on your network over mDNS (Avahi, `_homespeaker._tcp`) so the iOS app can find it
- installs a nightly update timer
- for the kiosk: starts Chromium full screen at login (labwc, Raspberry Pi OS Bookworm), turns off the taskbar in `/etc/xdg/labwc/autostart`, and unbinds the volume and menu keys in `~/.config/labwc/rc.xml` so a speaker's volume knob can't pop the taskbar over the browser

Options go after `bash -s --`, variables between `sudo` and `bash`:

```bash
curl -fsSL https://raw.githubusercontent.com/snow-jallen/homespeaker/master/install/install.sh | sudo HTTP_PORT=8080 bash -s -- --yes --kiosk
```

`--yes` accepts the defaults, `--kiosk` sets up the kiosk, `--no-start` skips starting, `--dry-run` prints what would happen, `--help` lists them. `HOMESPEAKER_REPO` and `HOMESPEAKER_REF` pick another repo or branch, and `HTTP_PORT` changes the web port (default 80). Re-running the installer leaves an existing `.env` alone. The `.env` it writes also sets `TZ` (your time zone, taken from the Pi), `PUID`, `MUSIC_DIR` and `AIRPLAY_NAME`; edit it and run `docker compose up -d` to change them. To remove everything except your music, run `install/uninstall.sh` with `sudo`.

## First run

Open `http://<pi-name>.local/` (or the Pi's IP address). Until you set a location, the app offers a short setup at `/setup`: your location (for the forecast), photos, optional features and an optional PIN. Every step has a Skip button, the location included. Until then the Home page shows a "Finish setting up this speaker" card (you can dismiss it); once you finish or skip past the last step the setup is marked done (`Setup:Completed`), and the card never appears once a location is saved or `Setup__Completed=true` is set. Features you turn on take effect right away; only a change to the photo source or Immich settings restarts HomeSpeaker, which takes a few seconds.

HomeSpeaker answers only to the names a home network uses: an IP address, `<name>.local`, a bare host name, `*.ts.net` (Tailscale) and similar. If you reach it through your own domain name, add it with `Security__AllowedHosts=music.example.com` (separate several with `;`). It also refuses clients from the public internet; if you really forward a port to it, set `Security__AllowPublicClients=true` and set an admin PIN.

Everything else is configured on the `/settings` page, which saves to the database in your music folder. Settings can also come from files and environment variables. Later sources win:

1. `appsettings.json` (built in)
2. settings saved on the settings page (the `AppSettings` table in `HomeSpeaker.db`)
3. environment variables (including `/opt/homespeaker/homespeaker.env`)
4. command-line arguments

An environment variable always wins, even when it is empty, and the settings page shows such a setting as locked. In an env file, write each `:` in a key as `__` (`Immich:BaseUrl` becomes `Immich__BaseUrl`).

For environment variables, edit `/opt/homespeaker/homespeaker.env` (the installer creates it from `homespeaker.env.example`) and run `cd /opt/homespeaker && sudo docker compose up -d`. The file is optional. It can hold API keys, so keep it readable only by you; if you create it yourself, use `sudo install -m 600 -o "$USER" -g "$(id -gn)" /dev/null /opt/homespeaker/homespeaker.env`, not a plain copy. To keep it somewhere else, set `HOMESPEAKER_ENV_FILE` in `.env`.

### Admin PIN

Set an optional PIN on the settings page (4 to 12 digits). With a PIN, these pages need it: `/settings`, `/setup`, `/autoplay` and `/album-art`. Everything else stays open, including the daily `/anchors` checklist. After 5 wrong tries in a minute from one address, that address is locked out for 60 seconds. That slows guessing but does not stop it: a 4-digit PIN can still be brute-forced over the network in a day or two, so use 6 or more digits if your network is not just family. Without a PIN, anyone on your network can change settings.

### Forgot the admin PIN

Add `Admin__ResetPin=true` to `/opt/homespeaker/homespeaker.env` and run `cd /opt/homespeaker && sudo docker compose up -d`. On startup HomeSpeaker deletes the saved PIN, so settings are open again. Then remove that line (it would clear the PIN on every start), run `sudo docker compose up -d` again, and choose a new PIN on the settings page.

## Music and photos

**Music.** Copy MP3s into the `music` folder (`MUSIC_DIR` in `/opt/homespeaker/.env`, `~/music` by default). The library rescans by itself when files change. Songs without embedded cover art show up on the `/album-art` page (also in the menu), grouped by album: it looks up covers on iTunes, MusicBrainz and Deezer, and embeds one in the MP3s only after you pick it and press Apply. If the tags don't find the right cover, search your own words, paste an image link, or paste, drop or choose an image of your own (any format your browser shows, GIF included; it's saved as a JPEG). Hide a group you don't want to fix, and it stays hidden. To use a network share, mount it (for example with `/etc/fstab`) and point `MUSIC_DIR` at the mount. The folder also holds the database, the photo cache and `.keys` (which keeps sign-ins valid across restarts), so it must be writable and is worth backing up.

Treat the music folder as private. The database `HomeSpeaker.db` stores the API keys and tokens you enter on the settings page (for example Govee and Immich) in plain text, and `.keys` holds the keys that sign the admin cookie: anyone who can read them can use your accounts or sign in as admin. Don't share the folder (or a parent of it) over SMB or NFS to people or devices you don't trust, not even read-only; share a separate folder of MP3s instead, or exclude `HomeSpeaker.db*` and `.keys`.

**Photos.** The ambient slideshow starts on a kiosk after `Ambient:IdleSeconds` without a touch. `Photos:Source` chooses where pictures come from:

- `folder`: `.jpg` and `.jpeg` files in `music/photos` (subfolders are fine). PNG and HEIC files are skipped.
- `immich`: one album from your Immich server (see below).

If `Photos:Source` is not set, Immich is used when it is configured, and the folder otherwise.

## Optional features

A feature is off, and its widgets hidden, until you configure it. Configure each on `/settings` or with the environment variable.

| Feature | Turn it on with |
| --- | --- |
| Blood sugar (Nightscout) | `NIGHTSCOUT_URL` |
| Room temperatures (Govee cloud) | `Temperature:ApiBaseUrl` (also set `Temperature:ApiKey`, without it there are no readings) |
| Room temperatures (Bluetooth) | `Temperature:Source=bluetooth` (plus the Bluetooth compose overlay) |
| Weather forecast | `Forecast:Latitude` and `Forecast:Longitude` |
| Anchors (daily habits) | `Features:Anchors=true` |
| Immich slideshow | `Immich:BaseUrl`, `Immich:AlbumId` and `Immich:ApiKey` |
| iOS push notifications | the four `PushNotifications:Apns:*` values, see below |

`GET /api/features` reports which features a server has on.

### Nightscout

Set `NIGHTSCOUT_URL` to your Nightscout site. The home page then shows your glucose.

### Govee temperature sensors

Get an API key in the Govee Home app (Profile, About, Apply for API Key). Set `Temperature:ApiBaseUrl` to `https://openapi.api.govee.com/router/api/v1/` (the settings page has a checkbox that fills this in) and `Temperature:ApiKey`. On the settings page, pick which sensor belongs to which room, or write `Temperature:Rooms` yourself as `Room: part of device name, another part; Next room: ...` (first match wins; a room with no patterns matches its own name).

- `Temperature:OutsideRoom` and `Temperature:IndoorRoom` name the rooms used for window advice (by default the outside room is the one called Outside).
- `Temperature:WindowAdvice` (default true) and `Temperature:WindowMinOutside` (default 50) control the "open the windows" hint.
- `TemperatureThreshold` (default 2) is the margin, in degrees F, within which two temperatures count as "about the same".
- `Units:Temperature` is `F` or `C`.

### Temperature sensors over Bluetooth (no Govee account)

Govee H5100-family thermometers (H5100, H5101, H5102, H5104) broadcast their readings over Bluetooth, so the speakers can read them directly: no API key, no gateway, and battery levels included. Set `Temperature:Source` to `bluetooth` (the settings page has a menu) and restart.

- Each speaker scans in short bursts (`Temperature:Bluetooth:ScanSeconds`, default 10, every `Temperature:Bluetooth:ScanEverySeconds`, default 60; the Pi's Bluetooth shares its radio with Wi-Fi, so it doesn't scan all the time).
- One speaker is the **hub**: leave `Temperature:HubUrl` empty there. On every other speaker, set `Temperature:HubUrl` to the hub's address (for example `https://kitchen.example.ts.net`). They send what they hear to the hub and show the hub's rooms, so sensors only one speaker can hear still show everywhere. When two speakers hear the same sensor, the hub keeps the newer reading, or within the same minute the stronger signal.
- On the hub's settings page, give each sensor a room (the list shows each sensor's Bluetooth name and address), or write `Temperature:BluetoothRooms` yourself as `Room: A4:38:30:34:00:01; Next room: ...`. Window advice and the outside/indoor rooms work as with the cloud.
- A reading 5 to 20 minutes old is shown with its age ("7 min old"); after 20 minutes the value is dropped and the room says "No reading for 34 min", and it no longer counts for window advice. A room whose sensor has never been heard says "No reading yet".

The container needs the host's D-Bus to talk to Bluetooth. Add the overlay the same way as the HTTPS one: download `docker-compose.bluetooth.yml` next to the compose file (`sudo curl -fsSL -o /opt/homespeaker/docker-compose.bluetooth.yml https://raw.githubusercontent.com/snow-jallen/homespeaker/master/docker-compose.bluetooth.yml`) and add it to `COMPOSE_FILE` in `/opt/homespeaker/.env`, e.g. `COMPOSE_FILE=docker-compose.yml:docker-compose.bluetooth.yml` (or `docker-compose.yml:docker-compose.https.yml:docker-compose.bluetooth.yml`). It mounts `/run/dbus` and `/etc/hostname` read-only. The D-Bus socket can reach other system services too (whatever the host lets your first user, uid 1000, do over D-Bus), so add the overlay only on speakers that use Bluetooth.

### Weather forecast

Set `Forecast:Latitude` and `Forecast:Longitude`. The forecast comes from Open-Meteo and needs no key.

### Anchors

Set `Features:Anchors` to `true` for anchors: the few things that hold down each person's day (up by 6, a walk, lights out). Add the people in your home at `/anchors/people`, give each their anchors (morning, during the day or evening, on chosen weekdays), and tick them off on the kitchen screen, any browser (`/anchors`; "This is me" adds a "My day" button for that browser) or the iPhone and Watch apps. The Home screen shows everyone's day at a glance.

With several speakers, keep anchors on one and point the others at it: Settings > Anchors > Anchor source, "Another HomeSpeaker" (`Anchors:Source=remote`, `Anchors:RemoteUrl`). Anchors can also come from another app that speaks the [anchor feed](docs/anchor-feed.md) (`Anchors:Feed:Name`, `Anchors:Feed:Url`, `Anchors:Feed:Token`), such as Metanoeo: feed URL `https://<metanoeo host>/api/household`, token from Metanoeo's admin portal under House displays.

### Immich

Set `Immich:BaseUrl`, `Immich:AlbumId` and `Immich:ApiKey` (the key is also accepted as `IMMICH_API_KEY`). The key needs the `asset.read`, `asset.view`, `album.read` and `face.read` permissions (or "all"). Only a small rotating set of photos is kept on the Pi. Tuning options: `Immich:SyncIntervalMinutes` (15), `Immich:SlideSeconds` (30), `Immich:MaxVideoSeconds` (60), `Immich:CacheSize` (40), `Immich:RotatePercent` (25), `Immich:VideoPrefetchAhead` (5; 0 turns video prefetch off) and `Immich:VideoPrefetchMaxMB` (300).

### iOS push notifications

Push notifications and background Live Activity updates only work on a server configured with an Apple Developer account's APNs key (all four values in `homespeaker-secrets.env.example`). The published app is tied to the developer's own keys, so on your own server the iPhone and Watch apps still work with live in-app updates, without background pushes.

## AirPlay

Answer yes to the AirPlay question in the installer, or add `COMPOSE_PROFILES=airplay` to `/opt/homespeaker/.env` and set `AIRPLAY_NAME` to the name senders should see. The receiver runs in its own `shairport-sync` container, shares the Pi's audio device, and uses the PulseAudio socket of the user in `PUID` (default 1000).

## Updates

The installer sets up a systemd timer, `homespeaker-update.timer`, that pulls the latest image and restarts every night. Check or run it:

```bash
systemctl list-timers homespeaker-update.timer
sudo systemctl start homespeaker-update.service
```

Images are only published after the unit tests pass, and are rebuilt every week on the latest .NET 10 and Ubuntu security updates, so the nightly update also keeps the runtime patched. Each image carries a build provenance attestation; to check that an image was built by this repository's GitHub Actions: `gh attestation verify oci://ghcr.io/snow-jallen/homespeaker:latest --repo snow-jallen/HomeSpeaker`.

To stay on a fixed version, set `HOMESPEAKER_IMAGE` in `/opt/homespeaker/.env` to a tag, for example `ghcr.io/snow-jallen/homespeaker:2026.10.22`. Builds from `master` are tagged `YYYY.M.D-<sha>` (see the repository's GitHub Packages page for the available tags); plain date tags like `2026.10.22` exist only for pushed release tags. To turn automatic updates off, run `sudo systemctl disable --now homespeaker-update.timer`. To update by hand: `cd /opt/homespeaker && sudo docker compose pull && sudo docker compose up -d`.

The nightly update refreshes the images, not `/opt/homespeaker/docker-compose.yml`. To pick up changes to the compose file (such as log rotation or container hardening), run the installer again: it replaces the compose file and leaves `.env` and `homespeaker.env` alone.

## HTTPS (optional)

The default install is plain HTTP on your home network. The HTTPS overlay adds port 443 with a certificate you provide:

1. Put a PFX file with no password at `<some folder>/certificate.pfx` (for example from `tailscale cert` plus `openssl pkcs12 -export`). It holds the private key unencrypted, so make it readable only by uid 1000, the container's user: `chmod 600 certificate.pfx` (owned by your first user).
2. In `/opt/homespeaker/.env`, set `CERT_DIR` to that folder and `COMPOSE_FILE=docker-compose.yml:docker-compose.https.yml`.
3. Download the overlay next to the compose file: `sudo curl -fsSL -o /opt/homespeaker/docker-compose.https.yml https://raw.githubusercontent.com/snow-jallen/homespeaker/master/docker-compose.https.yml`
4. Run `cd /opt/homespeaker && sudo docker compose up -d`.

Setting `COMPOSE_FILE` in `.env` matters: the nightly update runs plain `docker compose` in that folder and would otherwise restart the site without HTTPS.

## Telemetry (optional)

An Aspire Dashboard container can show logs, traces and metrics. Add `telemetry` to `COMPOSE_PROFILES` in `.env` (for example `COMPOSE_PROFILES=airplay,telemetry`), set `OTEL_EXPORTER_OTLP_ENDPOINT=http://aspire-dashboard:18889` in `homespeaker.env` (the env file, not `.env`), and run `docker compose up -d`. The dashboard has no login, so it only listens on the Pi itself, at `http://localhost:18888` (so the app's `/aspire` page only works in a browser on the Pi). From another computer, tunnel to it with `ssh -L 18888:localhost:18888 <user>@<pi-name>.local` and open `http://localhost:18888`.

## Developer quick start

Needs the .NET 10 SDK and ffmpeg (`winget install gyan.ffmpeg.shared` on Windows).

```powershell
dotnet build HomeSpeaker.sln
dotnet test HomeSpeaker.Server2.Tests
dotnet run --project HomeSpeaker.Server2 --launch-profile https   # https://localhost:7238
```

To see telemetry locally, run the Aspire Dashboard in a container and use the `https` launch profile:

```bash
docker run --rm -it -p 18888:18888 -p 4317:18889 -p 4318:18890 -e DOTNET_DASHBOARD_UNSECURED_ALLOW_ANONYMOUS=true -e DASHBOARD__OTLP__CORS__ALLOWEDORIGINS=http://localhost:5028 --name aspire-dashboard mcr.microsoft.com/dotnet/aspire-dashboard:9.0
```

`CLAUDE.md` describes the architecture. `DEPLOYMENT.md` is for the maintainer's own release pipeline. If you fork the repo, the build workflow publishes a multi-architecture image to your own GitHub Container Registry; deploys only run when you set the `DEPLOY_TARGETS` repository variable.
