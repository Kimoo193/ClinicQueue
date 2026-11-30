# Configuration

Keys below are read by the running API or Compose. Verify against `appsettings.json`, `appsettings.Development.json`, and `docker/docker-compose.yml` / `.env.example`.

## ASP.NET configuration

| Key | Purpose | Notes |
|-----|---------|--------|
| `ConnectionStrings:Default` | PostgreSQL — **application** role | Required for API. Connects as the non-owner, RLS-enforced role `clinicqueue_app`. Empty in base `appsettings.json` |
| `ConnectionStrings:Migrations` | PostgreSQL — **owner/admin** role | EF migrations + Hangfire schema (DDL). Owner role `clinicqueue`. Falls back to `Default` when unset (dev/tests) |
| `ConnectionStrings:Privileged` | PostgreSQL — **cross-tenant** role | SuperAdmin/platform handlers + background jobs. `BYPASSRLS` role `clinicqueue_bypassrls`. Falls back to `Default` when unset (dev/tests) |
| `ConnectionStrings:Redis` | Redis | If set, SignalR uses Redis backplane; if empty/missing, in-process SignalR |
| `Jwt:Issuer` | Token issuer | Default `ClinicQueue` |
| `Jwt:Audience` | Token audience | Default `ClinicQueue` |
| `Jwt:AccessTokenMinutes` | Access token lifetime | Default `15` |
| `Jwt:RefreshTokenDays` | Refresh lifetime | Default `30` |
| `Jwt:SigningKey` | HMAC signing key | Must be ≥32 characters at startup (fail-fast); empty in base appsettings |
| `Vapid:Subject` | Web Push subject | Default `mailto:ops@clinicqueue.app` |
| `Vapid:PublicKey` / `Vapid:PrivateKey` | Web Push | Empty until configured; send path logs if missing |
| `Hangfire:Enabled` | Register Hangfire | `false` in Development appsettings; `true` in Compose |
| `Hangfire:ServerOnly` | Worker-only process | Compose `hangfire-worker` sets `true` |
| `Pagination:DefaultPageSize` | List default | `20` |
| `Pagination:MaxPageSize` | List max | `100` |
| `Audit:RetentionDays` | Audit retention policy config | `730` (2 years) — ops must enforce storage |
| `Database:ApplyMigrationsOnStartup` | Dev auto-migrate | `false` by default; only applied when Development **and** true |
| `Cors:AllowedOrigins` | Browser origins | Empty array → deny cross-origin; Compose can set index `0` from env |
| `OpenApi:EnableUi` | Force OpenAPI UI | Production maps OpenAPI/Scalar only if Dev **or** this is `true` |
| `Sentry:Dsn` | Optional Sentry error tracking (`Sentry__Dsn`) | Unset/empty → Sentry is not initialised at all. Never commit a DSN |
| `Sentry:Environment` | Sentry environment tag (`Sentry__Environment`) | Defaults to `ASPNETCORE_ENVIRONMENT` |

Sentry privacy (health data): `SendDefaultPii=false`, request bodies are never captured, tracing and profiling are hard-disabled (not configurable; the diagnostic-source/EF/Npgsql span integration is off). `BeforeSend` and `BeforeSendTransaction` scrubbers remove request URL/query/headers/cookies/data/env and user data, **redact every exception message** (Npgsql/EF messages can embed values), and clear message, extra and non-basic contexts. All breadcrumbs are dropped. Events carry only exception type/stack, route, method and an opaque `clinic_id` tag. Release comes from the assembly informational version.

### SMS / phone verification (T114)

Offline patients (created by reception, `HasAppAccess=false`) self-activate at `/activate` with a 6-digit SMS code (`POST /api/v1/auth/phone-verification/request` then `/complete`).

| Key | Purpose | Notes |
|-----|---------|-------|
| `Sms:Provider` | Real SMS provider name (`Sms__Provider`) | Empty = `LoggingSmsSender` (no real SMS). **TODO(product owner):** only the logging sender exists; choose Twilio or a local Egyptian provider and implement `ISmsSender` + a case in `DependencyInjection.AddSmsSender`. Until then any non-empty value fails fast at startup |
| `Sms:CodePepper` | Secret HMAC key (min 32 chars) used to hash codes (`Sms__CodePepper`) | Required outside Development. Generate with `openssl rand -base64 48`; never commit. Rotating it invalidates outstanding codes (they expire in 10 min anyway) |

Behaviour: codes are stored only as HMAC-SHA256(pepper, phone:code), valid 10 minutes, 5 attempts then burned, one active code per phone, throttled to 1 per 60 s and 5 per hour per phone (plus the auth rate-limit policy). The request endpoint always returns an identical 202 for known, unknown and throttled phones.

- **Development:** with no provider, `LoggingSmsSender` writes the message (including the code) to the API log, and the pepper falls back to a value derived from `Jwt:SigningKey`.
- **Production without a provider:** the code is never logged and the request/complete endpoints return `503` ProblemDetails "SMS verification is not available" (also when `Sms:CodePepper` is missing).

Environment variable form uses `__` nesting, e.g. `ConnectionStrings__Default`, `Jwt__SigningKey` (as in Compose).

## Docker Compose env (`docker/.env.example`)

| Variable | Used for |
|----------|----------|
| `POSTGRES_PASSWORD` | Owner role `clinicqueue` (`ConnectionStrings__Migrations`) + `postgres-init` |
| `APP_DB_PASSWORD` | Non-owner app role `clinicqueue_app` (`ConnectionStrings__Default`, RLS-enforced) |
| `BYPASS_DB_PASSWORD` | Cross-tenant role `clinicqueue_bypassrls` (`ConnectionStrings__Privileged`) |
| `REDIS_PASSWORD` | Redis `requirepass` + API Redis connection |
| `JWT_SIGNING_KEY` | `Jwt__SigningKey` |
| `VAPID_PUBLIC_KEY` / `VAPID_PRIVATE_KEY` | Web Push |
| `CORS_ALLOWED_ORIGIN` | Optional single origin (`Cors__AllowedOrigins__0`) |
| `Sentry__Dsn` / `Sentry__Environment` | Optional API error tracking (commented out by default) |
| `Sms__Provider` / `Sms__CodePepper` | Optional SMS phone verification (commented out by default; see above) |
| `CLINICQUEUE_ALERT_WEBHOOK` | Optional health-monitor alerts |
| `CLINICQUEUE_BACKUP_PASSPHRASE_FILE` / `CLINICQUEUE_BACKUP_OFFSITE` | Backup overlay |

Copy to `docker/.env` (gitignored patterns cover secrets). Never commit real passwords or signing keys.

## Database roles (three-role RLS model)

Tenant isolation's final layer is PostgreSQL Row-Level Security, which is only effective if
the application does **not** connect as the table owner (owners bypass RLS unless `FORCE`d,
and even then superusers/`BYPASSRLS` roles skip it). Three roles separate these concerns:

| Role | Attributes | Used by | RLS |
|------|-----------|---------|-----|
| `clinicqueue` | owner, superuser | EF migrations (`ConnectionStrings:Migrations`), Hangfire schema | bypasses (owner/superuser) |
| `clinicqueue_app` | NOSUPERUSER, **NOBYPASSRLS** | every per-request query (`ConnectionStrings:Default`) | **enforced** |
| `clinicqueue_bypassrls` | NOSUPERUSER, **BYPASSRLS** | SuperAdmin/platform handlers + background jobs (`ConnectionStrings:Privileged`) | bypassed by design |

- The two non-owner roles are created on first cluster init by `docker/postgres-init/01-roles.sh`
  (passwords from `APP_DB_PASSWORD` / `BYPASS_DB_PASSWORD`). `ALTER DEFAULT PRIVILEGES` grants
  DML on tables the owner creates later (EF migrations), and the `AddForceRlsAndAppRoleGrants`
  migration additionally `FORCE`s RLS and grants DML explicitly (guarded by role existence).
- Cross-tenant access is **explicit**: platform handlers inject `IPrivilegedDbContext`; background
  jobs run through `PrivilegedJobActivator`, which marks the whole job scope privileged so the job
  and its collaborators share the `BYPASSRLS` connection. Everything else uses `AppDbContext`
  (app role, RLS-enforced). Never grant `BYPASSRLS` to `clinicqueue_app`.
- When `Migrations`/`Privileged` are unset (local dev, Testcontainers) they fall back to `Default`.

## Development defaults

`appsettings.Development.json` currently includes local Postgres credentials and a fixed JWT signing key for convenience. Treat as **machine-local only**; prefer user-secrets or env overrides for shared machines.

## Frontend

- Vite proxy targets are hardcoded in `web/vite.config.ts` (`localhost:8080`).
- UI clinic id may be stored in browser localStorage by the shell (not an auth boundary — JWT `clinic_id` is).
- Optional `web/.env` is unused for API base URL when using the Vite proxy (same-origin `/api`).

- `VITE_SENTRY_DSN` — optional, **build-time**. When unset the web app does not initialise Sentry (and does not add its error boundary). When set: no session replay, no tracing, all `dataCollection` categories (user info, cookies, headers, bodies, URL query params) disabled, `beforeSend` strips `user` and request query/cookies/headers/data, and `beforeSend` also redacts exception messages, and `beforeBreadcrumb` drops all breadcrumbs. Note `@sentry/react` v11 has no `sendDefaultPii` option; `dataCollection` replaces it.
