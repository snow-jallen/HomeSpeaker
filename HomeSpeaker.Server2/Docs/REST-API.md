# HomeSpeaker REST API

Every speaker (each Raspberry Pi) runs its own server; there is no central one. The iOS/watch app
(`HomeSpeakerMobile/Shared/APIClient.swift`), Siri shortcuts and the web UI's browser-side scripts use this API.

## Basics

- **Base URL**: the speaker itself. In Docker it listens on port 80 (443 with the HTTPS overlay).
  Locally: `http://0.0.0.0:5280` (`--launch-profile http`) or `https://localhost:7238` / `http://localhost:5028`
  (`--launch-profile https`).
- **JSON**: camelCase property names. Request bodies are matched case-insensitively.
- **OpenAPI**: `GET /openapi/v1.json`, in the Development environment only. There is no Swagger UI.
- **Errors**: a `4xx` carries a short message or an RFC 7807 problem (`application/problem+json`); validation
  failures are a validation problem with an `errors` map. An unexpected failure is a generic `500` problem with a
  `traceId`; the details go to the server log, never the response.
- **Auth**: there is none for the household API. Routes marked **Admin** need the `Admin` policy: open while no
  admin PIN is set; with a PIN, they need the `hs-admin` cookie from unlocking (`/unlock`, `POST /api/admin/unlock`).
  Without it the request is refused (a redirect to `/unlock` or a 401/403, never a success).
- **Contract**: routes, verbs and JSON field names the iOS app uses never change except additively.
  `ApiRouteTableTests` (route table snapshot) and `ApiContractTests` (JSON shapes) guard them.
- **Feature modules**: temperature, blood sugar, forecast, anchors and push routes exist only when that module is
  configured (`GET /api/features` says which are on); otherwise they 404.

## Songs — `/api/homespeaker`

| Method | Route | Notes |
|---|---|---|
| GET | `/songs?folder={text}` | All songs (`songId`, `name`, `path`, `album`, `artist`), optionally those whose path contains `folder` |
| PUT | `/songs/{songId}` | Rewrite the file's tags. Body `{ "name", "artist", "album" }` |
| DELETE | `/songs/{songId}` | **Admin.** Moves the file out of the library (soft delete) and rescans. 404 for an unknown id |
| POST | `/songs/{songId}/play` | Play now. `{ success, song }` |
| POST | `/songs/{songId}/enqueue` | Add to the queue. `{ success, song }` |
| POST | `/songs/play-by-artist?artist={name}` | Replace the queue with the artist's songs (album, then title order). `{ success, songCount, artist }` |
| POST | `/songs/enqueue-by-artist?artist={name}` | Queue the artist's songs |
| POST | `/songs/play-by-album?album={name}` | Replace the queue with the album |
| POST | `/songs/enqueue-by-album?album={name}` | Queue the album |
| POST | `/folders/{folder}/play` | Play every song whose path contains `folder` (one path segment) |
| POST | `/folders/{folder}/enqueue` | Queue them |

## Album art — `/api/homespeaker`

| Method | Route | Notes |
|---|---|---|
| GET | `/songs/{songId}/art` | The embedded picture. Its type comes from its bytes (JPEG, PNG, GIF or WebP; anything else is a 404), served with `Content-Security-Policy: sandbox; default-src 'none'`, `X-Content-Type-Options: nosniff`, an `ETag`/`Last-Modified` (`If-None-Match` gives 304) and `Cache-Control: public, max-age=86400`. 404s are cached for 5 minutes |
| PUT | `/albums/art?album={name}` | Body: the raw image, a JPEG or PNG of at most 5 MB (413 over that). The `Content-Type` is ignored; anything that isn't really a JPEG/PNG is a 400. Embedded as the front cover of every song on the album. `{ success, songsUpdated, album }` |

The admin album-art review page (`/album-art`) searches online covers; that runs inside the server, not over this API.

## Player — `/api/homespeaker`

| Method | Route | Notes |
|---|---|---|
| GET | `/player/status` | `elapsed`, `remaining` (TimeSpan strings), `stillPlaying`, `percentComplete`, `currentSong`, `volume`, `sleepTimerActive`, `sleepTimerRemainingMinutes`, `repeatMode`, `isStream`, `streamName`, `playingPlaylist` |
| GET | `/player/events` | Server-sent events: an `event: status` with the status above on connect, on every material change (song, play state, volume, repeat, sleep timer) and every 10 s as a heartbeat |
| POST | `/player/control` | Body `{ stop, play, clearQueue, skipToNext, setVolume, volumeLevel }`; each true flag runs in that order. Volume is clamped to 0-100 |
| POST | `/player/remove-from-playlist` | Take the playing song out of the playlist being played and skip it. 204, or 409 when no playlist is playing |
| POST | `/stream/play` | Body `{ "streamUrl": "https://..." }` (absolute http/https, else 400) |
| POST | `/player/sleep` | Body `{ "minutes": 30 }`, 1-720 (else 400). `{ success, minutes }` |
| DELETE | `/player/sleep` | Cancel the sleep timer |
| PUT | `/player/repeat` | Body `{ "enabled": true }`. `{ success, repeatMode }` |

## Queue — `/api/homespeaker`

| Method | Route | Notes |
|---|---|---|
| GET | `/queue` | The queued songs |
| PUT | `/queue` | Body `{ "songs": ["/music/a.mp3", ...] }` (paths) replaces the queue |
| POST | `/queue/shuffle` | Shuffle |
| DELETE | `/queue` | Clear |

## Playlists — `/api/homespeaker`

| Method | Route | Notes |
|---|---|---|
| GET | `/playlists` | `[{ name, alwaysShuffle, songs: [song] }]` |
| POST | `/playlists/{name}/play` | Play it (the status then reports `playingPlaylist`) |
| PUT | `/playlists/{oldName}/rename` | Body `{ "newName" }` (required) |
| DELETE | `/playlists/{name}` | Delete the playlist (the songs stay in the library) |
| POST | `/playlists/{name}/songs` | Body `{ "songPath" }`; creates the playlist if needed |
| DELETE | `/playlists/{name}/songs` | Body `{ "songPath" }` |
| PUT | `/playlists/{name}/reorder` | Body `{ "songPaths": [...] }` in the new order |

## Radio — `/api/homespeaker/radio` and `/api/streams`

| Method | Route | Notes |
|---|---|---|
| GET | `/api/homespeaker/radio` | `[{ id, name, url, faviconFileName, playCount, displayOrder }]` |
| POST | `/api/homespeaker/radio/{id}/play` | Play the station (counts a play) |
| POST | `/api/homespeaker/radio` | Body `{ name, url, faviconFileName?, faviconUrl? }`. 201 with the station. `faviconFileName` (an uploaded file) wins over `faviconUrl` (downloaded) |
| PUT | `/api/homespeaker/radio/{id}` | Same body; omit both favicon fields to keep the art |
| DELETE | `/api/homespeaker/radio/{id}` | 204 |
| GET | `/api/streams/image-search?q={text}` | Candidate station images from the web |
| POST | `/api/streams/upload-image` | Multipart field `file`: PNG, JPEG, GIF, ICO or WebP (checked by its bytes), under 2 MB. `{ filename }`, then served from `/favicons/{filename}` |

## YouTube — `/api/homespeaker/youtube`

| Method | Route | Notes |
|---|---|---|
| GET | `/youtube/search?q={text}` | `[{ title, id, url, thumbnail, author, duration }]`; 400 without `q` |
| POST | `/youtube/{videoId}/play?title={title}` | Stream the audio now. 400 for an invalid video id, 502 when YouTube refuses |
| POST | `/youtube/cache` | Body `{ "video": { title, id, ... } }`: download that video into `YouTube Cache/` as an MP3 (queued, 202). 400 for an invalid id |
| POST | `/youtube/download` | **Admin.** Body `{ "url" }`: a video or playlist link; queues every video (202, `{ playlistTitle, total, queued }`). 503 without ffmpeg, 502 when the link can't be read |
| GET | `/youtube/downloads` | The download queue: `[{ videoId, title, collection, status, progress, error }]` |
| GET | `/youtube/ffmpeg-status` | `{ available }` |

## Play by name (Siri) — `/api/homespeaker/media`

| Method | Route | Notes |
|---|---|---|
| GET | `/media/match?query={text}&kind={Playlist\|Stream\|Artist\|Album\|Song}&artist={name}` | The best match `{ kind, name, artist }`, or 404. `kind` and `artist` are hints |
| POST | `/media/play?query=...` | Plays the best match in place of what's playing; same response |

## Music files and history — `/api/music`

| Method | Route | Notes |
|---|---|---|
| GET | `/api/music/{songId}` | The audio file, with Range (seeking), `ETag` and `Last-Modified` |
| GET | `/api/music/recently-played?limit=20` | Newest first: `[{ songId, name, path, album, artist, playedAt }]` (`playedAt` UTC). `limit` is clamped to 1-200 |
| GET | `/api/homespeaker/offline/media?songPath={path}` | A song's MP3 for offline use on a phone, with Range, `ETag` and `Last-Modified` (304 on `If-None-Match`) |

## iOS Live Activities and push

| Method | Route | Notes |
|---|---|---|
| PUT | `/api/homespeaker/live-activities/{activityId}` | Body `{ "pushToken" }`: keep this Live Activity updated by APNs for 12 h (204) |
| DELETE | `/api/homespeaker/live-activities/{activityId}` | Stop (204, even if unknown) |
| PUT | `/api/homespeaker/push/installations/{installationId}` | Push module. Register a device: `{ installationId, platform, deviceToken, deviceName?, bundleId? }` |
| GET | `/api/homespeaker/push/installations/{installationId}` | Push module. `{ installationId, platform, isRegistered, bundleId, deviceTokenUpdatedUtc }` |
| POST | `/api/push/devices/register` | Push module (older clients) |
| DELETE | `/api/push/devices/{installationId}` | Push module |

## Features and household widgets

| Method | Route | Notes |
|---|---|---|
| GET | `/api/features` | `{ temperatureEnabled, bloodSugarEnabled, forecastEnabled, anchorsEnabled, pushEnabled, temperatureUnit ("F"\|"C"), photosEnabled }` |
| GET | `/api/temperature` | Temperature module. Rooms, outside/indoor, window advice (°F) |
| GET | `/api/temperature/capabilities` | Temperature module. Govee device capabilities |
| GET | `/api/temperature/sensors` | Temperature module. Bluetooth sensors heard |
| POST | `/api/temperature/readings` | Temperature module, hub only (409 elsewhere): up to 64 Bluetooth readings from another speaker |
| POST | `/api/temperature/refresh`, DELETE `/api/temperature/cache` | Temperature module |
| GET | `/api/bloodsugar` | Nightscout module. Current reading, staleness |
| POST | `/api/bloodsugar/refresh`, DELETE `/api/bloodsugar/cache` | Nightscout module |
| GET | `/api/forecast` | Forecast module. Tonight's low, today's and tomorrow's high |
| POST | `/api/forecast/refresh`, DELETE `/api/forecast/cache` | Forecast module |

## Anchors — `/api/anchors` (anchors module)

| Method | Route |
|---|---|
| GET | `/board?from={date}&to={date}` |
| GET, POST | `/people` |
| PUT | `/people/order` |
| PUT, DELETE | `/people/{personId}` |
| GET | `/people/{personId}/day?date={date}` |
| POST | `/people/{personId}/anchors` |
| PUT | `/people/{personId}/anchors/order` |
| PUT | `/anchors/{anchorId}` |
| POST | `/anchors/{anchorId}/retire`, `/anchors/{anchorId}/restore` |
| PUT | `/anchors/{anchorId}/days/{date}` (tick or untick a day; newest `clientUpdatedAt` wins) |

The feed contract between speakers and an external anchor source is `docs/anchor-feed.md`.

## Ambient photos — `/api/photos`

| Method | Route | Notes |
|---|---|---|
| GET | `/api/photos/next` | The next slide, or 204 when there are none |
| GET | `/api/photos/{id}.jpg` | A cached photo (immutable) |
| GET | `/api/photos/{id}/video` | An album video, from the prefetch cache or proxied live from Immich, with Range |
| POST | `/api/photos/{id}/hide` | Never show this photo again |
| POST | `/api/photos/sync` | Sync from the photo source now (202) |

## Settings, admin and diagnostics

| Method | Route | Notes |
|---|---|---|
| GET | `/api/settings` | **Admin.** Editable settings (secrets show only whether they're set) |
| PUT | `/api/settings` | **Admin.** Body: a map of setting keys (allow-list in `Settings/SettingKeys.cs`) to values |
| POST | `/api/settings/restart` | **Admin.** Restart the app to apply settings |
| POST | `/api/admin/unlock` | Form `pin`, `returnUrl` (with antiforgery token): sets the admin cookie. 5 wrong tries a minute, then a 60 s lockout |
| POST | `/api/admin/lock` | Form post: clears the admin cookie |
| GET | `/admin-check` | **Admin.** 204 when the caller is admin |
| GET | `/api/diagnostics` | CPU, memory, disk I/O and memory pressure for the last hour, recent library rescans, warning/error counts. Open from the box itself (`docker exec homespeaker curl -s localhost/api/diagnostics`), **Admin** otherwise |
| GET | `/health`, `/alive` | Health checks (`/alive` skips the database; Docker's HEALTHCHECK uses it) |
