# HomeSpeaker Deployment (maintainer pipeline)

This file describes the release pipeline the maintainer uses to keep their own Raspberry Pis up to date. A household that just wants to run HomeSpeaker should use the one-line installer in `readme.md` instead. Nothing here is needed for that.

## How a release flows

1. A push to `master` (or a `20*.*.*` tag) runs `build-and-push.yml`. Its first job builds the solution in Debug (warnings are errors) and runs `HomeSpeaker.Server2.Tests`; only if that passes does it build a multi-architecture image (linux/arm64 and linux/amd64) on top of the prebuilt base image `ghcr.io/<owner>/homespeaker-base:latest`, push it to `ghcr.io/<owner>/homespeaker` as `latest`, as `YYYY.M.D-<sha>`, and as the tag name for tag builds (the owner name is lowercased), and attach a build provenance attestation to it. A red test therefore stops the image, the deploy and the households' nightly update. (`ci.yml` runs the same build and tests on every branch and pull request.)
2. When a `master` build succeeds, `deploy.yml` runs once per entry in `DEPLOY_TARGETS`, on that entry's self-hosted runner. It checks that the runner runs as `DEPLOY_USER`, logs in to GHCR, checks for Docker Compose 2.24 or newer (and fails before stopping anything if it is older), renews the Tailscale certificate, writes a `.env`, pulls, restarts with the HTTPS overlay, waits up to 120 s for `/health` to report `Healthy` (and fails the job if it doesn't) and refreshes the touchscreen browser: on a Wayland (labwc) desktop it restarts Chromium with the command line it was running with, on X11 it presses F5 in the Chromium window with xdotool. Deploys run one at a time.
3. `build-base-image.yml` rebuilds the base image (ASP.NET Core 10.0 runtime plus sox, ffmpeg, vlc, with `apt-get upgrade`) when `Dockerfile.base` changes on `master`, every Monday (so .NET patch releases on the `10.0` tag and Ubuntu security fixes land without a code change), or when dispatched by hand. It never reuses a cached layer. A successful base build on `master` triggers `build-and-push.yml` again (`workflow_run`), so the app image, the Pis and the households all move to the new base. When one push changes `Dockerfile.base`, the push's own app build still uses the old base and deploys; the base build then triggers a second app build, which waits for the first (same concurrency group) and deploys again on the new base. Dispatch the base build once for a new owner or fork, and wait for it to finish, before the first app build. GitHub turns off scheduled workflows after 60 days without commits; re-enable it on the Actions page if that happens.

Check an image's provenance with `gh attestation verify oci://ghcr.io/<owner>/homespeaker:latest --repo <owner>/<repo>`.

Forks do not deploy: `deploy.yml` is skipped while the `DEPLOY_TARGETS` repository variable is unset.

## Repository variables

Set these under Settings, Secrets and variables, Actions, Variables (or with `gh variable set`). Deploy fails early with a clear message if one of the last three is missing.

| Variable | Meaning | Example |
| --- | --- | --- |
| `DEPLOY_TARGETS` | JSON array of `{runner, host, airplay_name}`: the self-hosted runner label, the Pi's host name (used by `enable-kiosk.yml` for the kiosk URL), and the AirPlay name | `[{"runner":"kitchen","host":"kitchen","airplay_name":"Kitchen HomeSpeaker"}]` |
| `TAILNET_DOMAIN` | Tailscale domain, used for the certificate (`<host>.<domain>`) | `example.ts.net` |
| `DEPLOY_TZ` | Time zone for the containers | `America/Denver` |
| `DEPLOY_USER` | Linux user on the Pis; home of `music`, `cert` and the secrets file | `pi` |

```bash
gh variable set DEPLOY_TARGETS --body '[{"runner":"kitchen","host":"kitchen","airplay_name":"Kitchen HomeSpeaker"}]'
gh variable set TAILNET_DOMAIN --body 'example.ts.net'
gh variable set DEPLOY_TZ --body 'America/Denver'
gh variable set DEPLOY_USER --body 'pi'
```

## What a Pi needs

- A self-hosted GitHub Actions runner labelled with the `runner` name from `DEPLOY_TARGETS`, running as `DEPLOY_USER` (uid 1000, the container's user; the deploy checks this before stopping anything), with Docker, the Docker Compose plugin 2.24 or newer, `curl`, `openssl` and `python3`.
- Passwordless `sudo` for exactly one command, `tailscale cert` writing the certificate and key to stdout. The workflow uses nothing else with `sudo`. In `/etc/sudoers.d/homespeaker-deploy` (edit with `sudo visudo -f /etc/sudoers.d/homespeaker-deploy`), with `DEPLOY_USER` and the Pi's `$(hostname).<TAILNET_DOMAIN>`:

  ```
  pi ALL=(root) NOPASSWD: /usr/bin/tailscale cert --cert-file - --key-file - kitchen.example.ts.net
  ```

  Spell out the whole command: a trailing `*` would let the runner add `--cert-file=<any path>` and write files as root. Alternatively, `sudo tailscale set --operator=pi` lets that user run `tailscale cert` without `sudo` at all (then drop `sudo` from the step).
- `/home/<DEPLOY_USER>/music` (the media folder) and `/home/<DEPLOY_USER>/cert`, owned by `DEPLOY_USER` (the deploy writes `certificate.pfx` there itself, mode 600). Earlier deploys left root-owned `<host>.<domain>.crt` and `.key` files there; nothing uses them now, so delete them with `sudo rm`.
- Optionally `/home/<DEPLOY_USER>/homespeaker-secrets.env`, which holds settings and secrets. The deploy only touches it to create it empty, mode 600, if missing (and warns if an existing one is readable by others); it never overwrites it. The template is `homespeaker-secrets.env.example`; create it with `install -m 600 homespeaker-secrets.env.example ~/homespeaker-secrets.env`.

The certificate is issued for the Pi's real hostname (`$(hostname)` on the runner), not for `host`, so `host` should match it. Only `enable-kiosk.yml` reads `matrix.host` (to build the kiosk URL `https://<host>.<TAILNET_DOMAIN>/?kiosk=1`); `deploy.yml` reads `runner` and `airplay_name`.

The deploy writes `.env` in the runner's workspace with `AIRPLAY_NAME`, `HOMESPEAKER_IMAGE`, `HOMESPEAKER_ENV_FILE`, `MUSIC_DIR`, `CERT_DIR`, `TZ`, `COMPOSE_PROFILES=airplay` and `PUID=1000`, and runs `docker compose -f docker-compose.yml -f docker-compose.https.yml -f docker-compose.bluetooth.yml` (the Bluetooth overlay mounts the host's `/run/dbus` and `/etc/hostname` read-only, for `Temperature:Source=bluetooth`; a target without Bluetooth adds `"bluetooth": false` to its `DEPLOY_TARGETS` entry, since the D-Bus socket reaches more than BlueZ). Containers have fixed names, so each Pi runs one stack. The telemetry profile is not enabled by deploy.

## Runner security

The repository is public and the deploy runners are the family's Pis, so:

- **Never approve a workflow run from a fork.** A pull request from a fork can change any workflow file, and "Approve and run" would run that code on a Pi as the runner user (Docker access is root-equivalent). Set Settings, Actions, General, "Approval for running fork pull request workflows" to its strictest option (approval for all external contributors), and close such PRs or check them out locally instead.
- **Everything in job logs and artifacts is public.** `deploy.yml`, `diagnose.yml`, `enable-kiosk.yml` and `refresh-browser.yml` print only container state, health JSON, image tags and counts; keep it that way (no app logs, configuration, URLs of family services or screenshots). Look at anything more over ssh.
- **Recommended hardening:** keep `sudo` limited to the exact `tailscale cert` line above; make runners ephemeral (`./config.sh --ephemeral`, re-registered with a fresh registration token by a service after each job) so nothing a job leaves behind persists; and, ideally, run the runner as a dedicated user with no desktop session. Today it has to be `DEPLOY_USER`, because it writes the certificate for the container's uid and refreshes that user's kiosk browser; a dedicated user would need group access to `cert` and the music folder, and the kiosk refresh moved to a timer on the Pi.
- **The alternative** is a pull-based deploy with no runner on the Pis at all: the households' `homespeaker-update.timer` (or a more frequent timer), driven by the image `build-and-push.yml` publishes. That gives up the immediate deploy, the certificate renewal and the kiosk refresh, which would move to timers on the Pi.

## Settings precedence

`appsettings.json`, then settings saved in the app (SQLite `AppSettings` table in the database on the music volume), then environment variables (including the secrets file), then the command line. Later wins, and an empty environment variable still overrides the database. Anything you put in the secrets file therefore locks that setting against the settings page.

## HTTPS overlay

`docker-compose.https.yml` adds port 443 and mounts `CERT_DIR` (required, containing `certificate.pfx`) at `/certs`, and sets Kestrel's default certificate. The Pi in this pipeline gets its certificate from `tailscale cert`, converted to a PFX with an empty password. A household install using the overlay must also put `COMPOSE_FILE=docker-compose.yml:docker-compose.https.yml` in `/opt/homespeaker/.env`, because the nightly update timer runs plain `docker compose` there.

## Local development

1. Copy `.env.example` to `.env` (git-ignored) when you want to override compose values locally.
2. For the app itself, use `dotnet user-secrets` or environment variables for keys such as `Temperature__ApiKey`; never commit them.
3. `homespeaker-secrets.env` is git-ignored; copy `homespeaker-secrets.env.example` to it on a Pi.

## Push Notifications

HomeSpeaker supports APNs-backed push notifications for registered iOS devices. Pushes are off until Topic, TeamId, KeyId and one of PrivateKeyBase64 or PrivateKeyPath are set. `UseSandbox` is separate: it only chooses the APNs environment.

### APNs configuration

Set these values in the secrets file or environment:

- `PushNotifications__Apns__Topic`
- `PushNotifications__Apns__TeamId`
- `PushNotifications__Apns__KeyId`
- `PushNotifications__Apns__PrivateKeyBase64` (base64-encoded contents of the `.p8` auth key)
- `PushNotifications__Apns__UseSandbox` (`true` for development/TestFlight-style sandbox, `false` for production APNs)

Optional: `PushNotifications__PollIntervalSeconds` (default 120, minimum 30).

### Device registration API

The canonical mobile flow is:

1. `PUT /api/homespeaker/push/installations/{installationId}` to register/update the APNs token
2. `GET /api/homespeaker/push/installations/{installationId}` to read current status

The iOS app keeps this flow registration-only. Alert categories and delivery rules stay server-side so the device UI can remain a simple push status surface.

Example registration payload:

```json
PUT /api/homespeaker/push/installations/ios-main-phone
{
  "installationId": "ios-main-phone",
  "platform": "ios",
  "deviceToken": "<hex-token>",
  "deviceName": "Jonathan's iPhone",
  "bundleId": "com.example.HomeSpeaker"
}
```

A simplified compatibility route also exists for direct registration/unregistration:

```text
POST /api/push/devices/register
DELETE /api/push/devices/{installationId}
```
