**English** · [繁體中文](CHANGELOG.zh-TW.md)
# Changelog

All notable changes to Entask are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [1.0.20] - 2026-12-17

### Changed

- Updated the runtime dependency `Microsoft.Bcl.Cryptography` to 11.0.1 and test tooling
  `Microsoft.NET.Test.Sdk` to 18.13.0.

## [1.0.19] - 2026-12-17

### Changed

- Updated web dependencies (npm minor/patch group, 27 packages): React and React DOM 19.3.1,
  Radix UI primitives, TanStack Query 5.108.7, axios 1.22.0, lucide-react 1.91.0, recharts
  3.11.3, zustand 5.1.0, oxlint 1.97.0, @formatjs/intl-localematcher 0.10.4, and others.

## [1.0.18] - 2026-12-17

### Security

- Updated the development server dependency `vite` to 8.4.4 to address CVE-2026-140097
  (affected versions 8.3.0 through 8.3.6 when the Vite dev server is exposed to the network).

### Fixed

- Project report: when there are no reviewed cards, the review approval rate now shows "—"
  instead of 100%.
- New project dialog: the team selector now preselects the current team (or the only team
  in which the user can create projects), without overriding a manual selection and
  resetting when the dialog is reopened.
- Team roles: permission codes in the roles list are now shown with localized names (the
  raw code remains in the tooltip).
- Connection banner: when a signed-in user regains the connection, a toast is shown instead
  of the green flow banner; the reconnecting and disconnected banners are unchanged.
- Login page: added a language selector in the top-right corner (follow browser / six
  locales).
- Project cards: empty or whitespace-only descriptions no longer render a placeholder.
- Card dialog: the delete button and its confirmation actions are now visually separated on
  the right.

## [1.0.17] - 2026-12-16

### Security

- `POST /api/auth/login` and `PUT /api/teams/{teamId}/members` with a missing or `null`
  username, `POST /api/auth/refresh` with a missing or `null` refresh token, and
  `PUT /api/me/password` with a missing or `null` current password now return their
  normal `401`/`400` responses instead of `500`.
- `POST /api/auth/users` with a missing or `null` password now returns the normal `400`
  password-validation error instead of `500`.
- Login attempts for the same account (after username normalization) are serialized per
  process, so a concurrent burst of wrong passwords cannot perform more than five password
  verifications on one instance before the account locks.
- `GET /api/me/work` now applies the same project-visibility rule as `GET /api/projects`
  to assigned cards and pending reviews, so an assignment that no longer grants project
  access no longer exposes card, project, board, or list names.
- Project and team permission checks (including `GET /api/teams/my-permissions` and the
  user performance report's team scope) ignore team-member rows whose role belongs to a
  different team.

### Fixed

- A `PUT /api/me/password` request waiting for another request's serialization lease now
  stops waiting when the client disconnects.

### Notes

- The startup migration `RemoveOrphanCardAssignments` removes existing orphan card
  assignments that were held only through legacy cross-team project-member rows (or
  otherwise no longer have valid project access). It deletes the affected `CardMembers`
  rows; users with a valid project membership, a project-team role carrying `project.*`,
  `board.*`, or `card.*` permissions, or the admin claim (including the pre-rename
  `taskify:admin` claim) are kept. For `CardReviews` it
  only soft-deletes active `pending` rows (sets `RemovedAt`); approved and rejected review
  history is preserved. The migration runs automatically at startup with no manual step;
  a read-only inventory query (including legacy cross-team team-member rows, which the
  migration does not delete) is in `docs/SELF-HOSTING.md` section 6.
- The login per-account serialization is per process: locks live in memory and each
  instance serializes independently, so N replicas can still perform up to N × 5 password
  verifications for one account before lockout takes effect.

## [1.0.16] - 2026-12-16

### Security

- Login requests with a missing or `null` password now return the same `401` response for
  existing and unknown accounts instead of `500` for existing accounts.
- Concurrent `PUT /api/me/password` requests for the same user are serialized per process,
  so within one instance a burst cannot perform more than five failed current-password
  verifications within the throttle window.
- Legacy cross-team project-member rows are ignored by project visibility, member counts
  and rosters, card-assignee and reviewer checks, copy, and work-log project scopes, and
  are deleted by the upgrade migration.

### Changed

- Runtime dependencies were updated to `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4
  and `Swashbuckle.AspNetCore` 10.3.1. CI actions were updated to `actions/checkout`
  v7.0.1, `actions/setup-dotnet` v6.1.0, and `actions/setup-node` v7.2.0; the public
  workflow also uses `gitleaks/gitleaks-action` v3.0.0. Test tooling was updated to
  `coverlet.collector` 10.1.1, `Microsoft.AspNetCore.SignalR.Client` 10.0.16,
  `Microsoft.NET.Test.Sdk` 17.14.2, and `xunit.runner.visualstudio` 3.1.5.

### Notes

- Upgrading removes existing cross-team project-role rows (a project member bound to a
  custom role from a different team). The code no longer accepts or honours them, and the
  startup migration deletes them so they cannot grant project visibility or card
  assignment.

## [1.0.15] - 2026-12-14

### Security

- Copying a card, list, board, or project now requires `project.edit` on the **source**
  project, not merely read access. Target-side checks are unchanged (`card.create`,
  `board.edit`, `board.create`, and `project.create` in the target team). The copy buttons
  for cards, boards, and lists are hidden when the user cannot edit the source project.
- Cross-team project copies no longer copy project membership. A copy into another team
  starts with no members; same-team copies keep members and roles.
- Role grants are limited to the granter's own effective permissions when assigning team
  members, creating or updating team roles, and assigning project members. Administrators
  are exempt.
- Project roles must be either global system templates or custom roles owned by the
  project's own team. Cross-team role bindings no longer contribute permissions, as
  defense in depth.
- Avatar uploads still accept individual files up to 5 MiB. The multipart request body
  limit is 6 MiB (the 5 MiB file cap plus 1 MiB of boundary and field headers), so the
  5 MiB file limit is no longer cut off by the global 1 MiB request limit.
- After 5 failed current-password attempts per user within 15 minutes, further
  password-change requests return `429` with `Retry-After`; a successful change resets
  the counter.
- Login attempts for unknown, locked, and disabled accounts verify against a dummy hash
  so they incur the same password-hash cost as a wrong-password attempt.

### Fixed

- Permission-denied responses use one shared error body shape across endpoints.

### Changed

- The bundled Caddy image is pinned to `2.11-alpine`, GitHub Actions in CI are pinned to
  commit SHAs, and Dependabot covers the Docker Compose stack.

### Notes

- API contract changes: copying a card, list, board, or project requires `project.edit`
  on the source project; cross-team project copies no longer copy membership; role grants
  must be subsets of the granter's effective permissions (administrators exempt); project
  roles must be global system templates or custom roles owned by the project's team, and
  cross-team role bindings no longer grant permissions; `PUT /api/me/password` returns
  `429` with `Retry-After` for further attempts after 5 failed current-password attempts
  within 15 minutes.
- The password-change throttle is per process: counters live in memory, reset on restart,
  and each instance counts independently, so N replicas allow up to N × 5 failed
  current-password attempts per user per 15-minute window.

## [1.0.14] - 2026-12-13

### Fixed

- The `check:ignore-safety` CI check no longer fails in the public repository when the
  private export pipeline (`tools/public-export/`) is absent. It skips that layer with a
  printed notice and still checks `.gitignore` and `.dockerignore`; a file that is tracked
  but missing from the working tree still fails. This fixes the red CI run on v1.0.13.

### Notes

- v1.0.13 is functionally identical to this release apart from this CI check.

## [1.0.13] - 2026-12-13

### Security

- The bundled compose stack publishes the application port on `127.0.0.1` only. Setting
  `APP_BIND_IP=0.0.0.0` widens it when you mean to.
- Optional TLS overlays run Caddy in front of the app: `docker-compose.tls.yml` with automatic
  HTTPS for a public domain, and `docker-compose.tls-internal.yml` with Caddy's local CA for a LAN.
  Both force the application port back to loopback and make Caddy the only trusted
  forwarded-headers peer; `X-Forwarded-For` and `X-Forwarded-Proto` are overwritten at the edge
  rather than appended to.
- Internal-CA mode strips HSTS, so an untrusted certificate cannot pin the host and lock the
  browser out of the site.
- The public CI workflow now also runs on a weekly schedule, so dependency advisories are picked
  up between pushes. Dependabot version updates are configured for NuGet, npm, and GitHub Actions.

### Changed

- The application port is loopback-only. A deployment that reached the plain port from another
  machine must set `APP_BIND_IP=0.0.0.0` or adopt one of the TLS overlays; see
  `docs/SELF-HOSTING.md`.

### Fixed

- Internal TLS mode works when `ENTASK_HOST` is an IP address. Browsers do not send SNI for IP
  literals, so Caddy could not select the certificate and closed the handshake; the bundled
  Caddyfile now sets `default_sni` to `ENTASK_HOST`.
- The Windows container build no longer excludes C# sources under `src/*/Storage/`; Docker
  Desktop matches `.dockerignore` case-insensitively, which broke the v1.0.12 image build.
- CI checks that `.gitignore`, `.dockerignore`, and the public-export excludes do not exclude any
  tracked C# file under `src/`.

### Notes

- Self-hosting docs now record that Docker Desktop (Windows/macOS) rewrites the source address
  of published ports, so per-client IP rate limiting sees one gateway address, and that remapping
  `TLS_HTTPS_PORT` requires opening the HTTPS port directly.

## [1.0.12] - 2026-12-13

### Security

- `POST /api/auth/logout` and the SignalR hub (`/hubs/collaboration`, including `/negotiate`) are now rate limited per client IP, with buckets separate from login and refresh. Defaults are 120 logout requests and 600 hub requests per minute in steady state; an idle bucket can burst to twice that in the first minute. The hub limit covers authenticated requests only, because authorization runs before the limiter.
- Member assignment endpoints return one generic error for an unknown user, a deactivated user, and an invalid role. Request-shape validation (a missing role list, an invalid time zone) runs before the target lookup, so the response no longer depends on whether the account exists.
- Attachment and avatar uploads now check the file header against the declared content type (PNG, JPEG, GIF, WebP, PDF, ZIP/OOXML, OLE2). Plain text and CSV are exempt because they have no reliable signature.
- Report export routes (CSV/JSON and Excel) now require both `from` and `to`, or neither. A single-sided export window is rejected because it can bypass the 366-day guard; the JSON report and drill-down routes keep single-sided windows.
- `POST /api/auth/logout` with a null refresh token returns `204` instead of `500`.
- Added a non-unique index on `RefreshTokens.TokenHash`, used by logout.

### Notes

- `AuthRateLimit__LogoutPermitLimit` and `AuthRateLimit__SignalRPermitLimit` configure the two new buckets.
- One database migration adds the index and runs at startup.

## [1.0.11] - 2026-12-12

### Security

- The public CI workflow now runs the NuGet and npm runtime dependency vulnerability scans. The 1.0.10 note described the private source repository's workflow; this release makes the public workflow match it.

### Notes

- Documentation and CI only. No runtime code, database migrations, or configuration changes.
- Self-hosting: `TrustAllProxies=true` also lets a directly reachable client choose its auth rate-limit partition; prefer `KnownProxies`. The guide now includes small-deployment login and refresh limits.
- `docker-compose.yml` now says the bundled stack is plain HTTP and must sit behind a TLS terminator.

## [1.0.10] - 2026-12-12

### Security

- Restricted `GET /api/users/{userId}/performance` to cards from teams the caller manages. A manager could previously see the target user's cards from every team, including teams they did not manage. Self and administrator views are unchanged.
- Added per-IP rate limiting to `POST /api/auth/login` and `POST /api/auth/refresh`. The default buckets are 120 login requests and 600 refresh requests per minute per IP (steady state; the first minute can burst to 240 and 1200). Rejected requests return `429` with a `Retry-After` header. The web client keeps the session when a refresh is rate limited and shows a rate-limit message on the login page. The defaults are sized for a shared office egress IP; deployments with larger shared IPs can tune `AuthRateLimit__LoginPermitLimit` and `AuthRateLimit__RefreshPermitLimit`. Per-account lockout (five failed attempts, 15 minutes) remains the password-guessing guard.

### Notes

- CI now scans NuGet and npm runtime dependencies for known vulnerabilities on every backend and frontend job. (Corrected in 1.0.11: this described the private source workflow; the public workflow gains the scans in 1.0.11.)
- No database migrations. If Entask runs behind a reverse proxy, configure `ForwardedHeaders` so login and refresh limits apply per client IP; without it, all clients share the proxy's bucket. The bundled `fly.toml` already reads `Fly-Client-Ip`.

## [1.0.9] - 2026-12-11

### Security

- Updated the .NET 10 Microsoft packages to 10.0.16, fixing a moderate-severity advisory in ASP.NET Core Identity (`Microsoft.AspNetCore.Identity.EntityFrameworkCore`, `Microsoft.Extensions.Identity.Core`) and a high-severity advisory in `Microsoft.Bcl.Cryptography`. The latter was pinned to 10.0.2 through the JWT bearer handler's IdentityModel dependency, so it is now referenced directly at the patched version.
- Updated `Microsoft.EntityFrameworkCore.Design`, `Microsoft.AspNetCore.Authentication.JwtBearer`, and `Microsoft.AspNetCore.Mvc.Testing` to 10.0.16 to keep the package graph on one patch level.

### Notes

- No database migrations or configuration changes.

## [1.0.8] - 2026-12-11

### Security

- Updated `react-router-dom` to 7.18.7, fixing a high-severity ReDoS in `matchPath`/`matchRoutes`, an open redirect in `redirect()`, a cross-scheme CSRF bypass in Origin validation, and an XSS issue in meta refresh attributes.
- Updated `ws` to 7.5.15, fixing a high-severity memory-exhaustion DoS. The package is only used by the SignalR client in Node.js environments; browser clients use the native WebSocket API.
- Updated the development-only `glob` (14.0.9) and `minimatch` (11.0.12) transitive dependencies used by the `i18next-parser` build check.
- The remaining development-only `i18next` advisory (a nested copy under `i18next-parser` with no patched version inside the parent's supported range) does not affect the production runtime.

### Notes

- No database migrations or configuration changes.

## [1.0.7] - 2026-11-09

### Security

- Fixed cross-account data exposure in the web app: signing out, switching accounts, or signing in from another tab now clears the shared query cache, stops the previous account's real-time collaboration connection, dismisses its notifications, and hydrates the new session from shared storage.
- Fixed deactivated and deleted users retaining API access with an already-issued access token (for up to 30 minutes). Every authenticated request, including SignalR negotiate, now checks account status and returns 401 `auth.sessionInvalid`.
- Fixed SignalR subscriptions surviving permission revocation: deactivating or deleting a user, removing a team or project member, or changing a role now aborts that user's live connections and invalidates the permission cache immediately. Reconnections re-check current permissions.
- Fixed login failing when `localStorage` is unavailable (private browsing or quota). Requests and token refresh now use the in-memory session; cross-tab token rotation is synchronised through `storage` events, and an in-flight refresh is discarded when the session changes, preventing refresh-token replay from revoking all sessions.
- Hardened refresh persistence so one account's tokens can never be written into another account's stored session, and a failed login write cannot resurrect the previous account.

### Notes

- No database migrations or configuration changes.

## [1.0.6] - 2026-11-03

### Security

- JWT signing keys are now validated at startup: `Jwt:Secret` must be at least 32 UTF-8 bytes, and an empty or short value now stops the host instead of failing later at login.
- Attachment uploads now enforce the documented 20 MiB file limit end to end: the multipart request body is capped at 21 MiB (20 MiB file plus 1 MiB boundary/header overhead), with an early `Content-Length` check. Previously the effective limit was close to 128 MiB.
- Downloading an attachment and creating a user now reject deactivated or deleted principals before any admin or permission check, returning 401 `auth.sessionInvalid`.
- `follow-redirects` was updated to 1.16.2, fixing the high-severity advisory that affected 1.16.0–1.16.1.

### Notes

- Deactivating an administrator revokes that user's refresh tokens, but an access token already issued remains valid until it expires (up to 30 minutes). Rotate `Jwt:Secret` if an access token is suspected to be compromised.
- No database migrations. Upgrade note: `Jwt:Secret` must be at least 32 UTF-8 bytes; attachments larger than 20 MiB are now rejected.

## [1.0.5] - 2026-10-21

### Fixed

- Security: the build- and test-only dependency `vite` was updated to 8.3.5, replacing a
  bundled `launch-editor` affected by three high-severity advisories (argument escaping and an
  existence-check bypass on Windows). The production transitive dependency `follow-redirects`
  was updated to 1.16.1, fixing two high-severity advisories where credential headers could
  leak across origins.
- Mobile: the member performance dossier now scrolls inside the viewport instead of extending
  below the bottom of the screen.
- Mobile: team report drill-down tables keep the card column readable; on narrow screens the
  table scrolls horizontally instead of wrapping one character per line.

### Notes

- No database migrations or configuration changes.

## [1.0.4] - 2026-10-21

### Fixed

- The frontend test suite no longer assumes which whitespace character sits between the date
  and the day period in the team report drill-down assertions; ICU versions differ there
  (U+2009 vs. U+0020), which is what made the 1.0.3 CI run fail. No user-visible change.

## [1.0.3] - 2026-10-21

### Added

- Team performance report explainability: each member's grade now comes with a breakdown of the
  completion tier, the on-time and first-pass-yield S-gate checks (thresholds and sample counts
  included), and any review-score adjustment with the average score it was based on.
- Drill-down from a member's completion, on-time, first-pass-yield and average-score figures to
  the exact cards or review entries behind them; rows the viewer may not read are counted
  separately instead of being removed silently.
- Deadline changes are recorded with their previous and new dates and appear in the on-time
  drill-down. History starts with this release; earlier changes have no previous value.

### Fixed

- The team report uses the full content width, the member action moved to the first column, and
  clickable figures now carry a visible affordance.
- The user management and system activity pages use the same page shell as the rest of the app.
- Printing a member dossier produces one page: the dialog no longer repeats on every printed
  page, and the app chrome, close button and avatar are left off the paper.

### Notes

- No database migrations or configuration changes.

## [1.0.2] - 2026-10-16

### Fixed

- Security: the bundled HTTP client `axios` was updated to 1.20.0, resolving 12 advisories
  (7 high) in the production dependency tree; the build/test-only dependencies `undici`,
  `vitest`, `brace-expansion` and `source-map-js` were updated to their patched versions.
- The CI workflow now declares explicit least-privilege `permissions` (`contents: read`),
  resolving three code-scanning findings. No user-visible change.

## [1.0.1] - 2026-10-16

### Fixed

- The frontend test suite no longer assumes which whitespace character sits between the date
  and the day period in Traditional Chinese date-time output; ICU versions differ there
  (U+2009 vs. U+0020), which is what made the 1.0.0 CI run fail. No user-visible change.

## [1.0.0] - 2026-10-16

Initial open-source release, licensed under the GNU Affero General Public License
version 3.0 only (AGPL-3.0-only).

### Added

- Kanban boards with drag-and-drop, list/card ordering, and per-project members; on touch
  screens a long press starts a drag, and a list's grip handle drags immediately
- Mind map view per project
- Card worklogs (estimated vs. actual hours), personal worklog page, and team worklog
- Project reports: status, workload, ratings, and worklog reports with selectable time windows
- Calendar and Gantt views, plus a bulk-editable table view
- Card review lifecycle: request review, approve, request changes, remove reviewer, with a
  confirmation step before a review is submitted
- Custom fields, tags, checklists, comments, attachments, global search, and notifications
- Role-based access control with project-scoped permissions
- Admin-only system activity log covering user lifecycle events; resetting a password also
  unlocks the account
- Cursor pagination ("load more") on card activity, comments, and the system activity log
- Hardened deployment defaults: containers run as a non-root user, health checks, security
  headers and a content security policy, and reverse-proxy forwarded-header support
- Six locales, including English and Traditional Chinese
- One-click self-hosting with Docker Compose; Fly.io deployment files included
- AGPL section 13 source offer on the login page and in the user menu

[1.0.9]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.9
[1.0.8]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.8
[1.0.7]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.7
[1.0.6]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.6
[1.0.5]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.5
[1.0.4]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.4
[1.0.3]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.3
[1.0.2]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.2
[1.0.1]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.1
[1.0.0]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.0
