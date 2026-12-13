# Restock

B2B distribution platform — ASP.NET Core 10 Web API, PostgreSQL 18, EF Core 10, Clean Architecture.

## Architecture

```
            ┌──────────────────────────────────────────┐
            │ Api             controllers, cookies,     │  composition root:
            │                 versioning, Swagger       │  wires everything
            └──────┬──────────────────────┬────────────┘
                   │                      │
                   ▼                      ▼
   ┌───────────────────────────┐   ┌──────────────────────────────┐
   │ Infrastructure            │──▶│ Application                  │
   │ EF Core + Npgsql, JWT     │   │ business logic (AuthService),│
   │ signing, BCrypt           │   │ interfaces, validation,      │
   │ implements Application's  │   │ Result / Error types         │
   │ interfaces                │   └──────────────┬───────────────┘
   └───────────────────────────┘                  ▼
                                   ┌──────────────────────────────┐
                                   │ Domain    entities, enums    │
                                   │           no dependencies    │
                                   └──────────────────────────────┘
```

Dependencies point inwards only. Application defines *what* it needs (`IApplicationDbContext`,
`ITokenService`, `IPasswordHasher`); Infrastructure provides it. So business rules know nothing
about PostgreSQL, JWT libraries or HTTP — `ArchitectureTests` fail the build if that ever changes.

| Project | Contains | May reference |
|---|---|---|
| `Restock.Domain` | Entities (scaffolded from the database), enums | nothing |
| `Restock.Application` | Use cases, abstractions, validators, `Result`/`Error` | Domain, EF Core abstractions |
| `Restock.Infrastructure` | `RestockDbContext`, token signing, password hashing | Application |
| `Restock.Api` | Controllers, auth/cookie handling, rate limiting, OpenAPI | Application, Infrastructure |

Two deliberate choices worth knowing:

- **No repository layer.** Application uses EF Core's `DbSet` through `IApplicationDbContext`.
  `DbSet` already is a repository and unit of work; wrapping it again mostly re-declares LINQ.
  What *is* hidden is the provider: Application never sees Npgsql or PostgreSQL error codes
  (a unique violation arrives as `UniqueConstraintViolationException`).
- **No MediatR or AutoMapper.** Both became commercially licensed in 2025, and at this size a
  service per feature plus hand-written mapping is clearer anyway.

## What is implemented

121 endpoints in 18 controllers. Swagger at `/swagger` documents each one; `docs/api-reference.html`
is the overview, with the 4 designed-but-unbuilt endpoints marked *planned*.

| Area | Endpoints | Highlights |
|---|---|---|
| Authentication | `/auth/*` (16) | JWT + rotating refresh tokens with reuse detection; sessions; email verification; password reset and change; one's own name and phone; each user's language |
| Companies | `/companies/*`, `/distributors`, `/admin/companies/*` | Approval queue; suspending a company ends its sessions |
| Staff | `/users/*`, `/roles` | Email invitations; roles limited to the company type; a company always keeps an admin |
| Addresses | `/addresses/*` | One default per company |
| Partnerships | `/partnerships/*` | Request, approve with terms (price list, credit limit, payment days, discount), suspend |
| Taxonomy | `/categories/*`, `/brands` | Category tree with materialized paths; Georgian names get Latin slugs |
| Products | `/products/*` | Full-text search (Georgian and Latin, prefix); bulk import with a per-row report |
| Pricing | `/price-lists/*` | Quantity-break tiers; one default list per distributor |
| Stock | `/warehouses/*`, `/inventory/*` | Row-locked adjustments; never below reserved stock |
| Catalog | `/catalog/*` | Approved partners only, priced per partnership, cached per shop |
| Cart & checkout | `/carts/*` | One cart per distributor; idempotent checkout; stock locks; credit check |
| Orders | `/orders/*` | Status workflow with stock effects, history, payments, overdue tracking |
| Waybills | `/orders/{id}/waybill`, `/waybills/*` | RS.ge lifecycle: issue, activate, close, cancel; every exchange stored |
| Integrations | `/integrations/*` | ERP connections with encrypted credentials; background sync of products, stock, prices |
| Notifications | `/notifications/*` | In-app, written atomically with the change they announce |
| Reports | `/reports/*` | Sales by Georgian business day, top products, receivables ageing |
| Audit | `/audit-logs` | Every change, who made it, from where |

### Simulators: what is real and what is not

RS.ge and the ERP systems are reached through interfaces (`IWaybillGateway`, `IErpConnector`).
In development and on the project's server they are served by **simulators**
(`Integrations:UseSimulators`), which follow the real lifecycles and validations, so everything
around them is built and tested. The simulated RS.ge keeps the state of its waybills in memory:
after an API restart, a waybill issued before it can no longer be activated, closed or cancelled
("Waybill not found"); new waybills work as before. The real clients
are stage-5 work and need what only the vendors can give:

- **RS.ge**: SOAP client for the waybill service. Needs test access and the official documentation
  to confirm waybill type codes, unit codes and error codes (see `RsWaybillTypes`). The gateway
  stores payloads in jsonb columns, so wrap the SOAP XML as `{"xml": "..."}`.
- **FINA, Optimo**: one `IErpConnector` each, registered in Infrastructure's `DependencyInjection.cs`
  with `AddHttpClient(...).AddStandardResilienceHandler()` for retries and timeouts.

Without simulators and without real clients, the app still starts: waybills answer "RS.ge client is
not configured" and ERP connections answer "Restock cannot talk to FINA yet".

Also still open: PDF invoices and waybill printouts (`GET /orders/{id}/invoice`,
`GET /waybills/{id}/print`), editing a waybill before activation (`PUT /waybills/{id}`), a
permission catalog for a role editor (`GET /permissions`), image resizing/thumbnails, an email outbox
table (queued emails are lost if the process stops before sending; acceptable at this scale).
Running on a server is described in [deploy/README.md](deploy/README.md).

## Layout

The React frontend is a separate repository, `restock_web`, checked out next to this one.

```
db/                         SQL schema: the source of truth (01_schema.sql, 02_seed.sql)
docs/                       Stage 2 report, database documentation, API reference
src/Restock.Domain/
src/Restock.Application/
  Abstractions/             interfaces Infrastructure implements
  Common/                   Result, Error, exceptions
  Auth/                     AuthService, commands, validators, errors, options
src/Restock.Infrastructure/
  Persistence/              RestockDbContext (scaffolded half + hand-written partials)
  Security/                 TokenService, BCryptPasswordHasher, JwtOptions
src/Restock.Api/
  Common/                   ApiControllerBase: Error -> ProblemDetails
  Controllers/V1/
  Auth/                     cookie, permission policies, claim helpers
  OpenApi/  RateLimiting/
tests/Restock.UnitTests/         architecture rules, token service, validators
tests/Restock.IntegrationTests/  AuthService and HTTP endpoints against a real PostgreSQL
demo/                       live demo: a scripted .http walkthrough and its own stack (see demo/README.md)
loadtest/                   k6 load test and a resource-limited stack (see loadtest/README.md)
deploy/                     running on a server: compose override, deploy script, steps (see deploy/README.md)
.github/workflows/          CI/CD: tests on every push; on master, image to GHCR and deploy to the server
docker-compose.yml          PostgreSQL, Redis, RustFS and the API
Dockerfile                  the API image (multi-stage, runs as non-root)
.env.example                every setting compose needs; copy to .env
global.json                 pins the .NET 10 SDK
Directory.Build.props       target framework and compiler settings for every project
Directory.Packages.props    every package version, in one place
```

## Running locally

### Option A: everything in Docker

```bash
cp .env.example .env        # fill in the CHANGE-ME values (openssl rand -base64 32)
docker compose up -d --build
```

| What | Where |
|---|---|
| API + Swagger | http://localhost:8080/swagger |
| RustFS console (files) | http://localhost:9001 - log in with `STORAGE_ACCESS_KEY` / `STORAGE_SECRET_KEY` |
| PostgreSQL | localhost:5433 (5433 so it can run next to another Postgres on 5432) |
| Redis | localhost:6379 |

On the first start of a fresh Postgres volume, every numbered migration in `db/` is applied in order
(`docker/postgres/apply-migrations.sh`). On an existing volume, apply new ones by hand:

```bash
docker compose exec -T postgres psql -U postgres -d restock -v ON_ERROR_STOP=1 < db/04_something.sql
```

### Option B: services in Docker, the API with `dotnet run` (for debugging)

```bash
docker compose up -d redis rustfs
# database: the compose one (port 5433), or your own PostgreSQL with db/NN_*.sql applied in order

cd src/Restock.Api
dotnet user-secrets set "ConnectionStrings:Restock" "Host=localhost;Port=5432;Database=restock;Username=postgres;Password=<password>"
dotnet user-secrets set "ConnectionStrings:Redis" "localhost:6379"
dotnet user-secrets set "Jwt:SigningKey" "<at least 32 random characters>"
dotnet user-secrets set "Integrations:EncryptionKey" "<openssl rand -base64 32>"
dotnet user-secrets set "Bootstrap:PlatformAdmin:Email" "admin@restock.ge"
dotnet user-secrets set "Bootstrap:PlatformAdmin:Password" "<at least 12 characters>"
dotnet user-secrets set "Storage:ServiceUrl" "http://localhost:9000"
dotnet user-secrets set "Storage:PublicBaseUrl" "http://localhost:9000"
dotnet user-secrets set "Storage:AccessKey" "<STORAGE_ACCESS_KEY from .env>"
dotnet user-secrets set "Storage:SecretKey" "<STORAGE_SECRET_KEY from .env>"
dotnet user-secrets set "Email:Resend:ApiKey" "<re_... - optional>"

dotnet run --launch-profile https      # https://localhost:7268/swagger
```

The compose API uses Redis database 1 and a `dotnet run` API database 0, so both can run at once
without sharing cache entries. The app refuses to start if a required setting is missing.

### Email (Resend)

Set `RESEND_API_KEY` in `.env` (or `Email:Resend:ApiKey` in user-secrets). Without it, emails are
written to the API log, links included. With Resend's test sender `onboarding@resend.dev` you can
only send to the address of your own Resend account; verify a domain in Resend and set `EMAIL_FROM`
(e.g. `Restock <noreply@restock.ge>`) to send to anyone.

Emails are queued and sent in the background, so a slow or failing provider never fails the request
that triggered them. Retries are safe: each email carries a Resend idempotency key.

### File uploads (RustFS)

Product images (`POST /products/{id}/images/upload`) and company logos (`PUT /companies/me/logo`)
go to the `restock-media` bucket, created on first upload with a policy that allows anonymous
**reads of objects only**: anyone can load an image by its URL, nobody can list or write the bucket.
Files are checked by content (JPEG, PNG, WebP; SVG is refused because it can carry scripts), capped
at 5 MB, stored under generated names, and served with a one-year cache lifetime.
## Tests

```bash
dotnet test
```

- **Unit tests** need nothing: architecture rules, domain rules, JWT issuing and validation,
  password hashing, input validation, paging, caching, file and email handling.
- **Integration tests** create a separate `restock_test` database from `db/*.sql` on every run
  and exercise both the services and the real HTTP pipeline (`WebApplicationFactory`). They never
  touch your development data. Point them at another server with `RESTOCK_TEST_PG`.
- **API contract tests** (`ApiContractTests`) check the generated OpenAPI document: every
  operation must have a summary, and paging must expose only `page` and `pageSize`.
- **Load tests** (`loadtest/`) measure how many concurrent users the API serves on limited CPU
  and memory. They run on demand, not with `dotnet test`; see [loadtest/README.md](loadtest/README.md).

## Languages

The platform is offered in Georgian (default) and English.

- **Each user has a language** (`users.preferred_language`): taken from `Accept-Language` at
  registration (or the `language` field), from the inviter's request for invitations, and
  changed with `PUT /auth/me/language`. `GET /auth/me` returns it, so clients can start in it.
- **Server-written text follows the recipient's language:** emails (`AccountEmails`) and
  notification titles and bodies (`NotificationTexts`), stored per recipient. Text a person typed
  (a rejection reason, a note) is passed through as written. All wording lives in those two
  files, Georgian next to English; a new order status or sync entity without a Georgian word
  does not compile.
- **Data in both languages:** categories require `nameEn`; products have an optional `nameEn`
  (ERPs supply Georgian names only). Product rows carry `categoryEn` next to `category`.
- **Error responses stay English**, with a stable `code` that clients translate.

## Conventions

**Warnings are errors** (`Directory.Build.props`), including NuGet vulnerability audits.

**Expected failures are `Result`s, bugs are exceptions.** A service returns `Result<T>`; a
failure carries an `Error` with a stable `code` (e.g. `auth.invalid_credentials`) and an
`ErrorType`. `ApiControllerBase.Problem(error)` maps it to an RFC 7807 response
(`application/problem+json`, with `code` and `traceId`). New features add an `XxxErrors` class
next to `AuthErrors`.

**Validation** lives in Application (FluentValidation), so it applies to every caller, not just
HTTP. Failures come back as `ValidationError` → 400 with field errors keyed by JSON name.

**Documentation is part of the contract.** Every public type carries an XML doc comment. Controller
actions document their behavior and error responses (`<summary>`, `<remarks>`, `<response>`), and
request and response models document their fields (`<param>` on records). Both feed the OpenAPI
document, so Swagger is the field-level API reference; `ApiContractTests` fails if an operation
has no summary. Comments in code explain *why*, not *what*.

**Every change is audited.** A service that changes business data calls `db.Audit(...)` before
`SaveChangesAsync`, so the audit entry commits or rolls back with the change. Sign-in events are
logged rather than audited; cart edits are drafts and are not audited.

**Single-use tokens are consumed atomically** (`TryConsumeAccountTokenAsync`): a conditional
UPDATE, so two concurrent requests with the same emailed link cannot both succeed.

**The database is defined in SQL, not by EF migrations.** Entities were generated with
`dotnet ef dbcontext scaffold` and hand-fixed, so **do not re-scaffold** and **do not run
`dotnet ef migrations add`**. A schema change is a new numbered SQL file in `db/` plus a matching
edit to the entity and `RestockDbContext`.

**Enums** in `Restock.Domain/Enums` must match the PostgreSQL enum types label-for-label, in the
same order — `EnumMappingTests` fails if they drift. Register new ones with `MapEnum` in
Infrastructure's `DependencyInjection.cs` and map the column in `RestockDbContext.Enums.cs`.

**Authorization** is by permission, not role: `[HasPermission("orders.approve")]`. Trading
endpoints also require `[Authorize(Policy = Policies.ActiveCompany)]`. Services get the caller from
`ICurrentUser` and scope every query to the caller's company; they never take a company id as a
parameter. Someone else's row answers 404, not 403, so its existence is not revealed.

**IDs are UUIDv7 created in C#** (`Guid.CreateVersion7()`), and the model declares them so
(`ValueGenerated.Never`). Without that, EF mistakes a new child added through a tracked parent for
an existing row and issues UPDATE instead of INSERT. The `DEFAULT uuidv7()` in SQL is a fallback.

**Concurrency.** Orders carry an optimistic version (PostgreSQL `xmin`); a conflicting save returns
409 `concurrent_update`. Stock is changed only under `SELECT ... FOR UPDATE` (`IInventoryLocking`),
always locked in id order so transactions cannot deadlock.

**Money and quantities** are `numeric` in the database, `decimal` in C#, and strings in JSON
(`"1284.50"`). Price arithmetic lives in one place: `Restock.Domain/Pricing/PriceMath.cs`.

**Idempotency.** Checkout accepts an `Idempotency-Key` header; keys live in Redis for 24 hours.

**Caching** (`IAppCache`, cache-aside). The category tree is cached for 10 minutes and cleared on
change. Catalog pages are cached per shop for 60 seconds under *generational keys*: each key holds
the current version of every distributor on the page, and any change to that distributor's
products, prices, stock or partnership terms bumps its version (`CatalogCache.InvalidateDistributorAsync`).
Call it after every commit that changes what a catalog shows. If Redis fails, requests fall through
to the database and `/health` reports Degraded rather than Unhealthy.

**Background work** runs in-process: `SyncWorker` executes queued ERP syncs, `OverdueInvoicesJob`
marks unpaid delivered orders overdue every hour. Syncs interrupted by a restart are failed at startup.

**Notifications** are added to the same unit of work as the change they announce
(`INotifier.NotifyAsync` before `SaveChangesAsync`), so a rolled-back change never notifies anyone.

**JSON** enums are snake_case strings matching the database (`"partially_paid"`).

## Configuration

| Section | Owner | Contents |
|---|---|---|
| `Jwt` | Infrastructure | Issuer, audience, signing key (user-secrets), access token minutes |
| `Auth` | Application | Refresh token days, reuse grace seconds, lockout policy |
| `RateLimiting` | Api | Requests per minute for login/register and for refresh |
| `App:FrontendBaseUrl` | Application | Base of links in emails (invitations) |
| `Bootstrap:PlatformAdmin` | Application | First platform administrator (user-secrets / env vars) |
| `ConnectionStrings:Redis` | Infrastructure | Redis; omit to cache in memory |
| `Integrations:EncryptionKey` | Infrastructure | AES-256 key for integration credentials (required) |
| `Integrations:UseSimulators` | Infrastructure | Serve RS.ge and ERPs from the built-in simulators (on in Development) |
| `Storage:*` | Infrastructure | ServiceUrl, PublicBaseUrl, AccessKey, SecretKey, Bucket - S3-compatible storage |
| `Email:From`, `Email:Resend:ApiKey` | Infrastructure | Sender address and Resend key; no key = log only |
| `UseHttpsRedirection` | Api | Off in containers, where TLS ends at the reverse proxy |
| `ForwardedHeaders:Enabled`, `:ProxyHops` | Api | Take the client's address from `X-Forwarded-For`, trusting that many proxies; only when the proxies are the sole way in (off by default) |
| `Cors:AllowedOrigins` | Api | The React app's origin(s) |

## Authentication

| Endpoint | |
|---|---|
| `POST /api/v1/auth/register` | Company (pending approval) + first admin user |
| `POST /api/v1/auth/login` | Access token in the body, refresh token in an HttpOnly cookie |
| `POST /api/v1/auth/refresh` | Rotates the refresh token. **409** = another tab refreshed at the same moment; retry once |
| `POST /api/v1/auth/logout` | Ends this session |
| `POST /api/v1/auth/logout-all` | Ends every session; access tokens stop working immediately |
| `GET /api/v1/auth/me` | Current user, company, roles, permissions, language, phone |
| `PUT /api/v1/auth/me` | Changes one's own first name, last name and phone (not the email); audited |
| `PUT /api/v1/auth/me/language` | Sets the language of the user's emails and notifications (`ka`, `en`) |
| `GET /api/v1/auth/sessions` | Signed-in devices |
| `DELETE /api/v1/auth/sessions/{id}` | Sign out one device |

- Access token: JWT, 15 minutes, never stored. Each token carries the user's **security stamp**,
  checked on every request (`SecurityStampCheck`, cached in Redis for at most a minute and cleared
  on rotation). Rotating the stamp rejects every access token issued before, from the next request
  on. It rotates when the user signs out everywhere, changes or resets their password, is
  deactivated or deleted, and when their company is suspended or rejected.
- Signing out **one** device ends that session's refresh token, but its current access token keeps
  working until it expires (at most 15 minutes): the stamp is per user, not per session.
- After a password change, the device that made the change gets 401 on its next request and must
  refresh once; its session is kept, so the refresh succeeds.
- Refresh token: 256 random bits, stored only as a SHA-256 hash, rotated on every use, delivered
  only as an `HttpOnly; Secure; SameSite=Strict` cookie.
- Replaying a refresh token rotated more than 10 seconds ago revokes the whole session (reuse
  detection). Within 10 seconds it is treated as a concurrent tab and refused without revoking.
- 5 failed logins lock the account for 15 minutes. Login and register are rate-limited per IP.
