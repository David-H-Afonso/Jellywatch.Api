# Jellywatch API

[English](README.md) · [Español](README.es.md) · [Web client](https://github.com/David-H-Afonso/Jellywatch.Front) · [Actions](https://github.com/David-H-Afonso/Jellywatch.Api/actions) · [Releases](https://github.com/David-H-Afonso/Jellywatch.Api/releases)

RESTful API for tracking Jellyfin watch activity with automatic metadata enrichment from TMDB, TVMaze, and OMDb.

## Features

- **Jellyfin Integration** — Automatic sync via webhooks and polling
- **Multi-User & Multi-Profile** — JWT authentication with per-user profiles
- **Metadata Enrichment** — TMDB (primary), TVMaze (air times), OMDb (ratings)
- **Watch Tracking** — Episode/movie states, watch history, user ratings
- **Statistics** — Year-in-review Wrapped, calendar view, upcoming episodes
- **Asset Proxy** — Local caching and serving of poster/backdrop images
- **Import/Export** — CSV/Trakt data import for migration
- **Translations** — Multi-language metadata from TMDB
- **Genre Tracking** — Genre breakdown and monthly insights

## Tech Stack

- **.NET 9.0** — ASP.NET Core Web API
- **Entity Framework Core 9.0** — SQLite provider
- **JWT Authentication** — BCrypt password hashing
- **Swagger/OpenAPI** — via Swashbuckle

## Prerequisites

- [.NET 9.0 SDK](https://dotnet.microsoft.com/download/dotnet/9.0)
- TMDB API key (recommended)
- Jellyfin server (optional, for auto-sync)
- OMDb API key (optional, for IMDb/RT ratings)

## Installation

```bash
git clone https://github.com/David-H-Afonso/Jellywatch.Api.git
cd Jellywatch.Api
cp .env.example .env
dotnet restore Jellywatch.Api.sln
```

Use `Copy-Item .env.example .env` on PowerShell. Set `JWT_SECRET_KEY` to a unique
random signing key, and `DATABASE_PATH` to a writable SQLite file for this instance.
Only configure Jellyfin and metadata keys needed by your local environment. The
API loads `.env` and applies SQLite migrations at startup.

```bash
dotnet run --project Jellywatch.Api.csproj --launch-profile http
```

The HTTP profile listens on **http://localhost:5011**. Open `/swagger` for the
API reference. `/health` reports database and Jellyfin health separately and
returns 503 if either component is unavailable.

## Production (Docker)

Use the versioned `ghcr.io/david-h-afonso/jellywatch-api:<version>` image in your
Compose project. The container listens on port **8080**. Set `DATABASE_PATH`
inside `/app/data` and keep that directory mounted for SQLite and image storage.
Store the JWT secret, Jellyfin key and optional metadata keys in the server
environment. Back up the data before upgrading.

## Build, test and publish

```sh
dotnet build Jellywatch.Api.sln --configuration Release
dotnet test Jellywatch.Api.sln --configuration Release --no-build
node scripts/versioning/cli.mjs install
```

Node.js 22+ is required only for the [commit versioning tools](scripts/versioning/README.md).
The tests in `tests/Jellywatch.Api.Tests` run with disposable data. Actions validate
every commit, test the project, and publish the verified `main` HEAD and a matching
GitHub release. Pushes to `ci/*` build an image without publishing it.

For startup errors, check the JWT key and SQLite permissions. If health reports
Jellyfin unavailable, check `JELLYFIN_BASE_URL` and `JELLYFIN_API_KEY` from the
API host. Use [GitHub Issues](https://github.com/David-H-Afonso/Jellywatch.Api/issues)
to report reproducible errors.

## Household connection

[Household integration](docs/household-integration.md) covers the exact callback
allowlist, grants without time-based expiry, access scopes and manual revocation.

## API Endpoints

### Authentication

| Method | Route                | Description       |
| ------ | -------------------- | ----------------- |
| POST   | `/api/auth/register` | Register new user |
| POST   | `/api/auth/login`    | Login             |
| POST   | `/api/auth/refresh`  | Refresh JWT token |

### Series

| Method | Route                               | Description                          |
| ------ | ----------------------------------- | ------------------------------------ |
| GET    | `/api/series/{profileId}`           | List series (sort, filter, paginate) |
| GET    | `/api/series/{profileId}/{id}`      | Series detail with seasons/episodes  |
| GET    | `/api/series/credits/{mediaItemId}` | Cast/crew credits                    |

### Movies

| Method | Route                               | Description                          |
| ------ | ----------------------------------- | ------------------------------------ |
| GET    | `/api/movies/{profileId}`           | List movies (sort, filter, paginate) |
| GET    | `/api/movies/{profileId}/{id}`      | Movie detail                         |
| GET    | `/api/movies/credits/{mediaItemId}` | Cast/crew credits                    |

### Stats

| Method | Route                             | Description               |
| ------ | --------------------------------- | ------------------------- |
| GET    | `/api/stats/{profileId}/wrapped`  | Year-in-review statistics |
| GET    | `/api/stats/{profileId}/calendar` | Monthly calendar view     |
| GET    | `/api/stats/{profileId}/upcoming` | Upcoming episodes         |

### Profiles

| Method | Route                | Description        |
| ------ | -------------------- | ------------------ |
| GET    | `/api/profiles`      | List user profiles |
| POST   | `/api/profiles`      | Create profile     |
| PUT    | `/api/profiles/{id}` | Update profile     |

### Profile Activity

| Method | Route | Description |
| ------ | ----- | ----------- |
| GET | `/api/profile/{profileId}/activity` | Paged event timeline |
| GET | `/api/profile/{profileId}/activity/titles` | One row per watched series/movie, ordered by its latest finished event |

The title summary accepts the standard paging, search, media-type, and date filters, plus `ratingStatus=rated|pending|unrated`.

### Media Search

| Method | Route                     | Description           |
| ------ | ------------------------- | --------------------- |
| GET    | `/api/mediasearch/search` | Search TMDB for media |
| POST   | `/api/mediasearch/add`    | Add media to library  |

### Assets

| Method | Route                             | Description          |
| ------ | --------------------------------- | -------------------- |
| GET    | `/api/asset/{mediaItemId}/{type}` | Proxied media images |

### Admin

| Method | Route                                   | Description           |
| ------ | --------------------------------------- | --------------------- |
| GET    | `/api/admin/users`                      | List users            |
| POST   | `/api/admin/media/refresh-all-metadata` | Queue bulk metadata refresh; returns 202 with job progress |
| GET    | `/api/admin/media/refresh-all-metadata/status` | Latest bulk metadata refresh progress (admin only) |
| POST   | `/api/admin/media/refresh-all-images`   | Bulk image refresh    |

### Data Import

| Method | Route                      | Description        |
| ------ | -------------------------- | ------------------ |
| POST   | `/api/data/import/preview` | Preview CSV import |
| POST   | `/api/data/import/confirm` | Execute import     |

## Configuration

Configuration via `appsettings.json` or environment variables:

| Setting                         | Description          |
| ------------------------------- | -------------------- |
| `JellyfinSettings:BaseUrl` / `JELLYFIN_BASE_URL` | Jellyfin server URL |
| `JELLYFIN_ALLOWED_URLS` | Optional, comma-separated. Only these Jellyfin addresses can sign in; list every address people type. Empty: any server, but one other than `JELLYFIN_BASE_URL` can only create plain accounts |
| `JELLYFIN_WEBHOOK_SECRET` | Optional. When set, webhooks must send it in the `X-Webhook-Secret` header |
| `JellyfinSettings:ApiKey`       | Jellyfin API key     |
| `TmdbSettings:ApiKey`           | TMDB API key         |
| `OmdbSettings:ApiKey`           | OMDb API key         |
| `JwtSettings:SecretKey` / `JWT_SECRET_KEY` | JWT signing key |
| `DatabaseSettings:DatabasePath` / `DATABASE_PATH` | SQLite database path |
| `CORS_ALLOWED_ORIGINS` | Comma-separated browser origins for production |
| `WebPush:Enabled` | Enable VAPID push registration and delivery (default `true`; delivery also needs VAPID keys) |
| `WebPush:PublicKey` / `WebPush:PrivateKey` / `WebPush:Subject` | Server-side Web Push VAPID configuration |
| `WebPush:MetadataRefreshEnabled` | Enable daily full-library metadata refresh (default `true`, independent of Push) |
| `WebPush:MetadataDailyHour` / `WebPush:MetadataTimeZoneId` | Daily start hour (default `3`) and timezone (default `Europe/Madrid`) |
| `WebPush:MetadataItemDelaySeconds` | Pause after each title finishes (default `5` seconds, minimum `1`) |
| `WebPush:WorkerIntervalSeconds` | Push delivery worker interval |

Generate a stable VAPID key pair once (for example, `npx --yes web-push generate-vapid-keys`) and store it in the API container environment:

```text
JELLYWATCH_WEBPUSH_ENABLED=true
JELLYWATCH_WEBPUSH_PUBLIC_KEY=<VAPID public key>
JELLYWATCH_WEBPUSH_PRIVATE_KEY=<VAPID private key>
JELLYWATCH_WEBPUSH_SUBJECT=mailto:you@example.com
```

The private key stays on the API server and must not be placed in the frontend. Serve Jellywatch on HTTPS,
sign in, then press **Enable notifications** once on each browser/device so the browser can grant permission
and register its subscription. Jellywatch's per-user season-notification preference defaults to enabled,
including existing accounts when this migration is applied; users can turn it off in Settings.

Production may also set `JELLYWATCH_WEBPUSH_PUBLIC_KEY`,
`JELLYWATCH_WEBPUSH_PRIVATE_KEY`, `JELLYWATCH_WEBPUSH_SUBJECT`,
`JELLYWATCH_METADATA_REFRESH_ENABLED`, `JELLYWATCH_METADATA_DAILY_HOUR`,
`JELLYWATCH_METADATA_TIMEZONE`, `JELLYWATCH_METADATA_ITEM_DELAY_SECONDS`, and `JELLYWATCH_WEBPUSH_WORKER_INTERVAL_SECONDS`.
At 03:00 Europe/Madrid, the worker queues the full library and processes one title at a time,
waiting five seconds after each title completes. A persistent daily marker prevents restart duplicates;
startup after 03:00 catches up today's cycle only. An active manual/daily refresh covers the current day
instead of creating a second job. Progress is available in Admin through the same status endpoint.
Keep the VAPID private key only in the API server environment. Users opt in on Settings
per browser/device. New-season and premiere notices are sent only to subscribed users with
a profile watch state of In Progress or Seen for the series. Premiere notices are scheduled
for 09:00 Europe/Madrid on the first episode's air date.

## Project Structure

```
Jellywatch.Api/
├── Application/
│   ├── Interfaces/    # Service interfaces
│   ├── Services/      # Business logic implementations
│   └── ServiceResult.cs
├── Common/            # Shared utilities and extensions
├── Configuration/     # App settings models, DI registration
├── Contracts/         # DTOs (request/response models)
│   └── External/      # External API response models
├── Controllers/       # API endpoints (MVC)
├── Domain/
│   ├── Entities/      # EF Core entity models
│   └── Enums/         # Domain enumerations
├── Infrastructure/
│   ├── BackgroundJobs/     # Hosted services
│   ├── ExternalServices/   # TMDB, TVMaze, OMDb, Jellyfin clients
│   └── Persistence/
│       ├── Configurations/ # IEntityTypeConfiguration classes
│       └── JellywatchDbContext.cs
├── Middleware/         # Error handling
├── Migrations/         # EF Core migrations
└── Program.cs          # App entry point
```

## License

Proprietary — All rights reserved.
