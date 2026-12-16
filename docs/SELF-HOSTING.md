**English** · [繁體中文](SELF-HOSTING.zh-TW.md)
# Self-hosting Entask

Entask ships one `docker-compose.yml` that builds the application image and runs it together with
PostgreSQL 18. You need a checkout of this repository and Docker; nothing else.

Every command below is run from the repository root — the directory that contains
`docker-compose.yml`.

> **Scope: trial-grade, not production-grade.** This setup exists so you can evaluate Entask, demo
> it, or run it for a small trusted group on a machine you control. Section 1 lists what it
> deliberately does not do. Read section 9 before you put a modified copy on the internet.

## 1. What this is, and what it is not

**What it is.** Two containers. `db` runs PostgreSQL with a named volume for its data directory.
`app` is built from `Dockerfile.fly`: it compiles the React SPA, publishes the .NET API, and serves
both from a single HTTP port (`8080` inside the container, `APP_PORT` on the host, default `8080`,
published on `127.0.0.1` only). The browser and the API are the same origin, so there is nothing to
configure for hostnames.

**What it is not.** It is a trial-grade deployment. In particular it has none of the following:

- **TLS is optional, not on by default.** The app port is published on `127.0.0.1` only, so the
  default stack is not reachable from other machines. To expose it, use the bundled Caddy override
  — automatic certificates for a public domain, or a local CA on a LAN (section 3.1) — or put your
  own TLS terminator in front (section 7). The API does not redirect HTTP to HTTPS; HSTS is
  emitted on HTTPS responses only.
- **No automated backups.** Section 5 shows the manual commands.
- **No monitoring, alerting, or log shipping.** Container logs go to the Docker log driver.
- **No high availability.** One database, one application instance, no replicas, no failover.
- **No resource limits.** The compose file sets no CPU or memory ceilings; the containers can use
  what the host gives them.
- **No secret management.** The three secrets are plain values in a `.env` file on disk, readable by
  anyone who can read the file. That file is gitignored (`git status` will never show it); keep it
  that way.

If you need any of the above, treat this stack as the application layer and build the rest around
it.

## 2. Requirements

- **Docker Engine with the Compose v2 plugin.** The commands below use `docker compose` (the plugin
  form), not the old `docker-compose` binary. Confirm with `docker compose version`. This stack was
  tested on Docker Engine 29.7.2 with Compose v5.5.1; any reasonably current Engine with Compose v2
  should behave the same.
- **One free TCP port on the host**, `APP_PORT`, default `8080`, published on `127.0.0.1` only.
  Only the `app` service publishes a port in the default stack; the `db` service publishes none
  and is reachable only from inside the compose network. The TLS overrides additionally publish
  TCP 80 and 443 (and UDP 443 for HTTP/3) for Caddy.
- **The images.** `db` runs `postgres:18-alpine` — PostgreSQL 18, 18.6 at the time of writing. The
  compose file pins the PostgreSQL major version by tag, not by digest, so you get the current 18.x.
  The `app` image is not pulled from anywhere: it is built locally from `Dockerfile.fly`, which uses
  `node:22-alpine`, `mcr.microsoft.com/dotnet/sdk:10.0` and `mcr.microsoft.com/dotnet/aspnet:10.0`.
- **CPU and memory.** No minimum is measured or published here. The running side is PostgreSQL 18
  plus the .NET application; the first build additionally runs `npm ci`, the Vite production build,
  `dotnet restore` and `dotnet publish` inside the build stage, and that build is the demanding
  part. Size the host like a small PostgreSQL deployment and let the build use more than the runtime
  needs.
- **Disk.** Budget for the image layers, the build cache, and two volumes that grow with your data.
  Section 3 lists the sizes of the images this stack pulls and builds.

## 3. Quick start

```bash
cp .env.example .env      # then edit the three required values (section 4)
docker compose up -d --build
curl http://localhost:8080/api/health
```

The health check prints `{"status":"ok"}` — if you changed `APP_PORT` from its default, use that
port instead of `8080` in this `curl` and in the URLs below. Open `http://localhost:8080` in a
browser and log in with the admin account (`ADMIN_USERNAME`, default `admin`, and the
`ADMIN_PASSWORD` from your `.env`).

**The first build takes minutes, not seconds.** It compiles the React SPA (`npm ci` plus
`npm run build`) and the .NET solution (`dotnet restore` plus `dotnet publish`). Measured on the
author's machine on 2026-10-05, uncontended:

- **First build: 149 s** (`docker compose build --no-cache app`). That figure **excludes pulling
  images** — the run had zero `Pulling` lines. On a fresh machine you additionally download
  `postgres:18-alpine` (about 304 MB) and the base images (`node:22-alpine`,
  `mcr.microsoft.com/dotnet/sdk:10.0`, `mcr.microsoft.com/dotnet/aspnet:10.0`), so do not read
  149 s as the total time to a running site on a machine that has never built this before.
- **Rebuild with nothing changed: 6 s** (every step `CACHED`).
- **Application image: about 247 MB** (247,143,308 bytes).

**Both containers have healthchecks.** `db` runs `pg_isready`, and `app` runs
`curl -fsS http://127.0.0.1:8080/api/health` every 30 s (20 s grace period, 3 retries). `app` also
waits for `db` to be healthy before it starts, so `docker compose ps` showing both `healthy` is the
machine's answer; the honest "it is up" test is still the `curl` above.

### 3.1 TLS with the bundled Caddy (recommended for anything beyond localhost)

The app port is published on `127.0.0.1` only. To let other machines connect, add one of the two
Caddy overrides — a public domain with automatic Let's Encrypt certificates, or Caddy's local CA
on a LAN:

```bash
# Public domain. Put ENTASK_DOMAIN=entask.example.com in .env first; DNS must point at this
# host and TCP 80/443 must be reachable from the internet.
docker compose -f docker-compose.yml -f docker-compose.tls.yml up -d --build

# LAN / no public domain. Put ENTASK_HOST=192.168.1.10 (an IP or a LAN hostname) in .env.
docker compose -f docker-compose.yml -f docker-compose.tls-internal.yml up -d --build
docker compose -f docker-compose.yml -f docker-compose.tls-internal.yml cp \
    caddy:/data/caddy/pki/authorities/local/root.crt ./entask-ca.crt   # import this on your devices
```

Both overrides enforce two things in configuration, not in documentation:

- **The app port stays on `127.0.0.1`.** `ports: !override` replaces the base port list, so
  `APP_BIND_IP=0.0.0.0` in `.env` cannot widen it while an override is in use. Caddy reaches the
  app over the compose network (`app:8080`).
- **Caddy is the only forwarded-headers peer** (`ForwardedHeaders__TrustAllProxies=true`, safe
  because the app is loopback-only). Caddy overwrites `X-Forwarded-For` and `X-Forwarded-Proto`
  (`header_up` in `deploy/caddy/`) instead of appending to them, so a forged client header cannot
  choose the auth rate-limit partition or the recorded token address.

Mode notes:

- **Domain mode** obtains and renews certificates automatically, and the `caddy_data` volume keeps
  them across container rebuilds. Caddy forwards the WebSocket upgrade on `/hubs/collaboration`
  without extra configuration.
- **Internal mode** serves a certificate from Caddy's local CA; devices show a warning until you
  import `root.crt`. HSTS is stripped in this mode on purpose — pinning an untrusted certificate
  would turn a one-time warning into a lockout. Use domain mode when you want HSTS.
- The container port stays `8080`. Check through the edge with
  `curl https://<host>/api/health` (add `-k` in internal mode).
- If TCP 80/443 are already taken on the host, set `TLS_HTTP_PORT` / `TLS_HTTPS_PORT`; the
  container ports do not change. **Domain mode cannot obtain a certificate while those are
  remapped**: Let's Encrypt validates over the real ports (HTTP-01 on 80, TLS-ALPN-01 on 443).
  Remapping is for local checks or internal mode; for a public domain either keep 80/443 or
  configure a DNS challenge. For a local check, open the mapped HTTPS port directly — the HTTP
  port always redirects to `https://<host>` on port 443, regardless of `TLS_HTTPS_PORT`.
- **Docker Desktop (Windows/macOS) does not preserve client IPs.** Published ports are NATed by
  Docker Desktop, so Caddy (and therefore the app) sees its gateway address — e.g. `172.20.0.1` —
  for every LAN client. The app's per-IP auth rate limits then share one bucket. This is a
  Docker Desktop behaviour, not an app setting; use Docker on a Linux host (or Docker Desktop's
  mirrored networking mode, where available) when per-client IPs matter.

Two acceptance checks ship with the repo: the app port is loopback-only (including from the LAN
address), and a forged `X-Forwarded-For` does not reach the app. Run them against a live stack:

```powershell
# Domain mode; internal mode adds -ComposeOverride docker-compose.tls-internal.yml -Insecure.
# -AdminPassword may be omitted: the script then reads ADMIN_PASSWORD from ./.env.
powershell -NoProfile -File tools/acceptance/tls-smoke.ps1 `
    -BaseUrl https://entask.example.com
```

## 4. The three values

Copy `.env.example` to `.env` and fill in the three required values. The rest have defaults and can
be left alone. `.env` is gitignored — never commit it, and keep your own copy of it somewhere safe.

| Variable | What it is | Generate | If it is wrong |
|---|---|---|---|
| `POSTGRES_PASSWORD` | Password of the `entask` database role. It is given to the `db` container **and** interpolated into the connection string the app uses. | `openssl rand -hex 24` | Empty: compose refuses to start (section 8, item 1). Containing `;` or a quote: it is inserted verbatim into a connection string and breaks it, and the app then restarts in a loop without the error pointing at this cause. |
| `JWT_SECRET` | Signing key for the access tokens. | `openssl rand -hex 32` (32 bytes / 256 bits — required) | Empty: compose refuses to start (section 8, item 1). Shorter than 32 bytes: rejected at runtime when tokens are signed or validated — HS256 requires a key of at least 256 bits, and the app does not check the key at startup. |
| `ADMIN_PASSWORD` | Password of the admin account created on first boot. At least 8 characters, including at least one uppercase letter, one lowercase letter, one digit and one non-alphanumeric character (`src/Entask.Api/Program.cs` overrides only the length minimum; the other four rules are ASP.NET Core Identity's defaults). | anything that meets those rules, or a generated one | Empty: compose refuses to start (section 8, item 1), and no account exists to log in with. Rejected by the identity policy: the app fails at startup, the container restarts, and `docker compose logs app` names the rule that rejected it. Changing it later has no effect — see section 8, item 1. |

The optional values you may care about are `ADMIN_USERNAME` (default `admin`), `APP_PORT`
(default `8080`), `APP_BIND_IP` (default `127.0.0.1`), and the two TLS-mode values `ENTASK_DOMAIN`
and `ENTASK_HOST` described in section 3.1.

When a required value is missing or empty, Compose refuses to start before anything runs and names
the variable it is missing — the exact message is in section 8, item 1.

These values initialize the stack rather than configure it, and that is true of `POSTGRES_PASSWORD`
in particular. It is used only when the database directory is first created: the PostgreSQL
entrypoint skips initialization entirely on a directory that already contains a database, so editing
the value afterwards leaves the password stored in the database untouched while the app starts
sending the new one — and the app can no longer connect. If you really have to change it, change the
database role's password inside the database to match.

## 5. What persists

Two named volumes, prefixed with the compose project name `entask`:

| Volume | Mounted at | Holds |
|---|---|---|
| `entask_pgdata` | `/var/lib/postgresql` in `db` | The database itself. |
| `entask_storage` | `/app/storage` in `app` | Uploaded **attachments** (`/app/storage/attachments`) and **avatars** (`/app/storage/avatars`). |

- `docker compose down` removes the containers and the network but **keeps both volumes**. Verified:
  after `down` followed by `up -d`, both volumes were still there, and the project, the avatar and
  the attachment all came back unchanged (each was sha1-compared through the API before and after
  the restart).
- `docker compose down -v` **deletes both volumes.** Everything is gone: no database, no
  attachments, no avatars. Verified.

The `pgdata` mount point is `/var/lib/postgresql`, not `/var/lib/postgresql/data`. That is
deliberate for PostgreSQL 18, which keeps its data in a version subdirectory of the parent
directory. If you edit that path, the PostgreSQL entrypoint refuses to start and prints the mount it
considers unused — a loud failure in `docker compose logs db`, not a silent one.

**Logging in is not proof that your data survived.** The admin account is re-created on boot
whenever it does not exist (section 8, item 1), so "I can still log in" is not evidence that the
database volume persisted. Check for data you created instead.

**Back up the database:**

```bash
docker compose exec -T db pg_dump -U entask -d entask > entask-backup.sql
```

**Restore it** (into a database that is empty, or with the tables dropped first):

```bash
cat entask-backup.sql | docker compose exec -T db psql -U entask -d entask
```

**Back up attachments and avatars** — they are files on the `storage` volume and are **not** in the
database dump:

```bash
docker compose cp app:/app/storage ./entask-storage-backup
```

Restoring the files is the same operation in reverse:

```bash
docker compose cp ./entask-storage-backup/. app:/app/storage
```

## 6. Upgrading

```bash
git pull
docker compose up -d --build
```

`--build` is not optional after a code change. Without it, Compose reuses the image that is already
on the machine: the container restarts, `docker compose ps` shows it `Up`, and you are still running
the old code. This is the most common way to be fooled by this stack — see section 8, item 4.

**The host port is loopback-only now.** Releases up to v1.0.12 published the app port on every
interface. If you reach the stack from another machine and do not use the bundled Caddy, set
`APP_BIND_IP=0.0.0.0` in `.env` — or better, adopt section 3.1. Without that change the upgrade
looks like "the site stopped answering" while both containers are healthy.

Database migrations run automatically at application startup: the API applies the EF Core migrations
before it starts serving (`src/Entask.Api/Program.cs`). There is no separate migration step, and
there is nothing to run against the database by hand. Migrations only move forward — going back to
an older commit does not undo a schema change.

The `RemoveOrphanCardAssignments` startup migration removes existing orphan card assignments that
were held only through legacy cross-team project-member rows (or otherwise no longer have valid
project access). It deletes the affected `CardMembers` rows; users with a valid project membership,
a project-team role carrying `project.*`, `board.*`, or `card.*` permissions, or the admin claim are
kept. For `CardReviews` it only soft-deletes active `pending` rows (sets `RemovedAt`); approved and
rejected review history is preserved. To inspect what the migration will remove before upgrading,
run this read-only query against the database (`card_member` rows will be deleted,
`pending_review` rows will be soft-deleted, and `cross_team_team_member` counts legacy team-member
rows whose role belongs to a different team — permission checks and project visibility already
ignore them, but this migration does not delete them):

```sql
WITH orphan_card_members AS (
    SELECT cm."CardId", cm."UserId"
    FROM "CardMembers" AS cm
    JOIN "Cards" AS c ON c."Id" = cm."CardId"
    JOIN "Lists" AS l ON l."Id" = c."ListId"
    JOIN "Boards" AS b ON b."Id" = l."BoardId"
    JOIN "Projects" AS p ON p."Id" = b."ProjectId"
    WHERE NOT EXISTS (
        SELECT 1
        FROM "ProjectMembers" AS pm
        JOIN "Roles" AS r ON r."Id" = pm."RoleId"
        WHERE pm."ProjectId" = p."Id"
          AND pm."UserId" = cm."UserId"
          AND (r."TeamId" IS NULL OR r."TeamId" = p."TeamId"))
      AND NOT EXISTS (
        SELECT 1
        FROM "TeamMembers" AS tm
        JOIN "Roles" AS tr ON tr."Id" = tm."RoleId"
        JOIN "RolePermissions" AS rp ON rp."RoleId" = tr."Id"
        JOIN "Permissions" AS perm ON perm."Id" = rp."PermissionId"
        WHERE tm."TeamId" = p."TeamId"
          AND tm."UserId" = cm."UserId"
          AND (tr."TeamId" IS NULL OR tr."TeamId" = tm."TeamId")
          AND (perm."Code" LIKE 'project.%'
               OR perm."Code" LIKE 'board.%'
               OR perm."Code" LIKE 'card.%'))
      AND NOT EXISTS (
        SELECT 1
        FROM "AspNetUserClaims" AS uc
        WHERE uc."UserId" = cm."UserId"
          AND ((uc."ClaimType" = 'entask:admin' AND uc."ClaimValue" = 'true')
               OR uc."ClaimType" = 'taskify:admin')
),
orphan_pending_reviews AS (
    SELECT cr."Id"
    FROM "CardReviews" AS cr
    JOIN "Cards" AS c ON c."Id" = cr."CardId"
    JOIN "Lists" AS l ON l."Id" = c."ListId"
    JOIN "Boards" AS b ON b."Id" = l."BoardId"
    JOIN "Projects" AS p ON p."Id" = b."ProjectId"
    WHERE cr."RemovedAt" IS NULL
      AND cr."Status" = 'pending'
      AND NOT EXISTS (
        SELECT 1
        FROM "ProjectMembers" AS pm
        JOIN "Roles" AS r ON r."Id" = pm."RoleId"
        WHERE pm."ProjectId" = p."Id"
          AND pm."UserId" = cr."ReviewerUserId"
          AND (r."TeamId" IS NULL OR r."TeamId" = p."TeamId"))
      AND NOT EXISTS (
        SELECT 1
        FROM "TeamMembers" AS tm
        JOIN "Roles" AS tr ON tr."Id" = tm."RoleId"
        JOIN "RolePermissions" AS rp ON rp."RoleId" = tr."Id"
        JOIN "Permissions" AS perm ON perm."Id" = rp."PermissionId"
        WHERE tm."TeamId" = p."TeamId"
          AND tm."UserId" = cr."ReviewerUserId"
          AND (tr."TeamId" IS NULL OR tr."TeamId" = tm."TeamId")
          AND (perm."Code" LIKE 'project.%'
               OR perm."Code" LIKE 'board.%'
               OR perm."Code" LIKE 'card.%'))
      AND NOT EXISTS (
        SELECT 1
        FROM "AspNetUserClaims" AS uc
        WHERE uc."UserId" = cr."ReviewerUserId"
          AND ((uc."ClaimType" = 'entask:admin' AND uc."ClaimValue" = 'true')
               OR uc."ClaimType" = 'taskify:admin')
),
cross_team_team_members AS (
    SELECT tm."Id"
    FROM "TeamMembers" AS tm
    JOIN "Roles" AS r ON r."Id" = tm."RoleId"
    WHERE r."TeamId" IS NOT NULL
      AND r."TeamId" <> tm."TeamId"
)
SELECT 'card_member' AS kind, COUNT(*) AS rows FROM orphan_card_members
UNION ALL
SELECT 'pending_review', COUNT(*) FROM orphan_pending_reviews
UNION ALL
SELECT 'cross_team_team_member', COUNT(*) FROM cross_team_team_members;
```

Take a backup (section 5) before an upgrade, then check `curl http://localhost:8080/api/health`
afterwards. The build itself is the same build as in section 3: minutes when something actually
changed, seconds when every step is `CACHED`.

## 7. Behind your own reverse proxy

The stack publishes one HTTP port, on `127.0.0.1` by default. Either use the bundled Caddy
(section 3.1) or terminate TLS at your own proxy and forward to that port. If your proxy runs on
another host, set `APP_BIND_IP=0.0.0.0` so the port is reachable — and read the forwarded-headers
notes below before you do.

**Keep one origin.** The SPA, the API and the collaboration hub are all served from the same host
and port: the front end calls `/api/...` and `/hubs/collaboration` on relative URLs
(`web/src/lib/api.ts`, `web/src/lib/collaboration.ts`), so a new hostname needs no rebuild. Forward
the whole path space to the app; do not route `/api` to a different host than the SPA.

**WebSocket upgrade must reach the hub.** Real-time collaboration goes through the SignalR hub at
`/hubs/collaboration` (`src/Entask.Api/Hubs/CollaborationHub.cs`, mapped in
`src/Entask.Api/Program.cs`). Your proxy has to let the WebSocket upgrade through on that path. If
it does not, the client is not restricted to WebSockets (`web/src/lib/collaboration.ts` names no
transport) and will try the fallbacks — server-sent events, then long polling — and a proxy that
buffers or times out those responses leaves **real-time collaboration silently not working** while
every other page keeps behaving normally. This is the failure that looks most like "the app is
broken" without anything being broken — presence indicators and live updates simply never arrive.

**The block below is not output from this stack** — no proxy was exercised when this was tested. It
is the standard shape an nginx location needs for the hub, and the equivalent settings exist in
every reverse proxy:

```nginx
location /hubs/ {
    proxy_pass http://127.0.0.1:8080;
    proxy_http_version 1.1;
    proxy_set_header Upgrade $http_upgrade;
    proxy_set_header Connection "upgrade";
    proxy_set_header Host $host;
    proxy_read_timeout 3600s;
}
```

`1.1` and the two upgrade headers are the load-bearing lines. The long read timeout keeps an idle
WebSocket from being cut every minute.

Two more things worth knowing when you put a proxy in front:

- `APP_PORT` changes only the host-side published port. The container always listens on `8080`, so
  the proxy target is `<host>:<APP_PORT>`.
- The API does read `X-Forwarded-For` and `X-Forwarded-Proto` (those two, and not the host or
  prefix headers), so the client address and the scheme it records come from your proxy — once that
  proxy is trusted. Only loopback is trusted by default, so a proxy on another host has to be named
  in `ForwardedHeaders__KnownProxies` (or set `ForwardedHeaders__TrustAllProxies=true`, which trusts
  any peer and is only for a proxy address you cannot pin). `TrustAllProxies=true` also lets a
  client that can reach the app directly choose its own forwarded IP — and with it the auth
  rate-limit partition. Use `KnownProxies` whenever you can. Until you do that, anything that records
  a client address — for example the address recorded alongside a refresh token — records your
  proxy's address.
- `X-Forwarded-Proto` is what `Request.IsHttps` follows, and HSTS hangs off that (outside
  Development). The application still has no HTTPS redirection and no secure-cookie policy, so a
  TLS-terminating proxy in front of plain HTTP does not produce redirect loops.

### Auth rate limits

Since v1.0.10, `POST /api/auth/login` and `POST /api/auth/refresh` are rate limited per client IP.
The defaults are 120 login and 600 refresh requests per minute in steady state; a bucket that has
been idle can burst to twice that in the first minute. They are sized for a shared office egress,
not per user:

| Deployment | `AuthRateLimit__LoginPermitLimit` | `AuthRateLimit__RefreshPermitLimit` |
|---|---|---|
| 1–10 users | 20 | 30 |
| 10–100 users behind one egress IP | 120 (default) | 600 (default) |
| Larger or multiple sites sharing an IP | raise as needed | raise as needed |

`POST /api/auth/logout` (default 120/min) and the SignalR hub at `/hubs/collaboration`, including
`/negotiate` (default 600/min), use the same per-IP mechanism with their own buckets. The hub limit
covers authenticated requests only: anonymous requests are rejected by authorization before the
limiter runs, so its purpose is absorbing reconnect storms, not anonymous probing. Adjust them with
`AuthRateLimit__LogoutPermitLimit` and `AuthRateLimit__SignalRPermitLimit`.

The limits are per IP (a hashed partition of the client IP), not per account. Per-account lockout —
five failed logins, then 15 minutes — remains the password-guessing guard. If you run behind a
proxy, configure `ForwardedHeaders` first (above); otherwise every client shares the proxy's bucket.

`PUT /api/me/password` has a separate per-user throttle: after five failed current-password
attempts within 15 minutes, further requests return `429` with `Retry-After`, and a successful
change resets the counter. Its state is held in process memory: a restart resets it, and each
application instance counts independently, so with *N* replicas a user can make up to
5 × *N* failed current-password attempts per 15-minute window before further attempts are
throttled. It is a per-process speed bump, not a global quota.

## 8. Troubleshooting

These are the failures that do not announce themselves.

**1. There is no account to log in with.**

The admin account is created at startup only when it does not already exist
(`src/Entask.Identity/AdminSeed.cs`: `if (admin is null)`).

With `ADMIN_PASSWORD` empty, Compose refuses to start and no account is created at all. The exact
message (the text after the colon comes from the guard written into `docker-compose.yml`):

```
error while interpolating services.app.environment.Seed__AdminPassword: required variable ADMIN_PASSWORD is missing a value: 在 .env 設定 ADMIN_PASSWORD（≥8 字元）
```

`JWT_SECRET` and `POSTGRES_PASSWORD` produce the same shape of message, naming their own variable.

**Changing `ADMIN_PASSWORD` later does not change an existing account's password.** The seed skips
accounts that already exist, so a new value in `.env` takes effect only on a database that does not
contain that account. On an instance that is already running, change the password from inside the
application while logged in, or start over with a fresh `pgdata` volume. Editing `.env` and
restarting will look like nothing happened.

**Changing `ADMIN_USERNAME` later does not rename anything.** The seed looks the account up by name
on every boot, so a different name creates a second admin account and leaves the existing one
untouched.

**2. The application container never starts because the database is not ready.**

`app` does not start until the `db` healthcheck (`pg_isready -U entask -d entask`) passes. While the
database is unhealthy, the app container sits in `Created` and the site never answers — there is no
partial state where the UI loads and only the database is missing.

```bash
docker compose ps        # is db healthy? is app stuck at "Created"?
docker compose logs db   # why the database is unhappy
```

One way to get there: if the `pgdata` volume is mounted anywhere other than
`/var/lib/postgresql`, the PostgreSQL 18 entrypoint refuses to start and names the mount it
considers unused. That failure is loud — the same message repeats in `docker compose logs db` — but
the visible symptom up in the app is only "the site does not load".

**3. The port is already in use.**

If `APP_PORT` collides with something else on the host, `docker compose up -d` fails and the Docker
daemon reports:

```
Bind for 127.0.0.1:8080 failed: port is already allocated
```

Set a different `APP_PORT` in `.env` and run `docker compose up -d` again. Nothing else in the
stack needs to change; the port inside the container stays `8080`.

**4. You pulled but did not rebuild.**

`docker compose up -d` without `--build` reuses the image already on the machine. The container
restarts, looks perfectly healthy, and runs the old code — the change you just pulled is nowhere in
the running system. Always `docker compose up -d --build` after changing the source. If you are not
sure whether the running container has your change, rebuild and watch the build output: steps that
are not `CACHED` are the ones that reflect your change, and a build where everything is `CACHED`
means the image is already up to date with the files in the working tree.

**5. Caddy cannot obtain a certificate (domain mode).**

Let's Encrypt validates over the public internet. `docker compose logs caddy` names the failing
challenge; the usual causes are DNS not pointing at this host, TCP 80/443 blocked by a firewall or
another process, the host ports remapped (`TLS_HTTP_PORT` / `TLS_HTTPS_PORT` — HTTP-01 and
TLS-ALPN-01 need the real 80/443), or the domain being requested before DNS propagates. Caddy retries with backoff;
fix the cause and restart the `caddy` service. The issued certificate and the account key live in
the `caddy_data` volume — do not delete it casually; repeated failed validation can hit Let's
Encrypt rate limits.

**6. The browser does not trust the certificate (internal mode).**

Internal mode uses Caddy's local CA. Import the exported `root.crt` into the trust store of each
device (OS and browser), or keep clicking through the warning for a trial deployment. HSTS is
stripped in this mode on purpose: the app would otherwise send `Strict-Transport-Security` for a
certificate the browser does not trust, and a pinned host refuses the one-time exception. Domain
mode keeps HSTS.

## 9. License and your obligations

Entask is licensed under the **GNU Affero General Public License v3.0 (AGPL-3.0)**. The full text is
in `LICENSE`; the License section of the [README](../README.md#license) states the same and is the
project's own summary.

- **Self-hosting it unmodified:** you have no additional obligation. The source link shown inside
  the application points at the upstream repository, which is the code you are running.
- **Self-hosting a modified copy:** if you change the application (rename it, white-label it, change
  its behaviour — [`docs/REBRANDING.md`](REBRANDING.md) section 1 is the list of what can be
  changed) and then let other people use it over a network, **you are the party AGPL-3.0 §13 applies
  to.** You must prominently offer everyone who interacts with it remotely an opportunity to receive
  the Corresponding Source **of your version**. Concretely: change `SOURCE_URL` in
  `web/src/lib/source-offer.ts` to point at your own source and rebuild — that is the value the
  in-app link renders from. `docs/REBRANDING.md` section 1, item 11, covers exactly this row and is
  worth reading in full before you rename anything.

The test is the version you run, not the upstream version. `LICENSE` §13 says a modified version
"must prominently offer all users interacting with it remotely through a computer network ...
an opportunity to receive the Corresponding Source **of your version**". Nothing checks this
automatically; no test turns red if you forget.
