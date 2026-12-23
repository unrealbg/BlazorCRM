# Blazor CRM (ASP.NET Core / .NET 10)

A compact but complete CRM sample built with Blazor Server, EF Core (PostgreSQL), ASP.NET Core Identity, JWT, SignalR, Quartz, OpenTelemetry, and a layered architecture.

The solution demonstrates real-world practices: CQRS via MediatR, multi-tenancy, caching, rate limiting, telemetry, and background jobs.

## Solution layout

- src/Crm.Domain — domain models and enums
- src/Crm.Application — application layer (CQRS/MediatR, interfaces, validation, permissions)
- src/Crm.Infrastructure — infrastructure (EF Core DbContext, migrations, Identity, services, Quartz, SignalR hub)
- src/Presentation/Crm.Web — Blazor Server app + minimal APIs
- src/Presentation/Crm.UI — shared Blazor UI components
- src/Background/Crm.Worker — .NET Worker (BackgroundService)
- tests/\* — test projects

## Features

- Blazor Server UI: Companies, Contacts, Deals, Tasks, Activities, Dashboard and details pages
- EF Core + PostgreSQL; migrations applied on startup in Development, on request in production
- ASP.NET Core Identity + roles (Admin/Manager/User), Cookie login (web) and JWT (API)
- Multi-tenancy by subdomain, with tenant checks on every read and write
- MediatR pipeline behavior for permissions (PermissionBehavior)
- Notifications addressed to one user or one tenant, with an authenticated SignalR hub for external clients
- Quartz scheduled jobs (RemindersSweepJob every 5 min) with persistent store (PostgreSQL)
- Output caching, Response compression, CORS, Rate limiting, Health checks
- OpenTelemetry (traces/metrics) with OTLP exporter
- File storage (IAttachmentService, LocalFileStorage) + download endpoint

## Screenshots

![Blazor CRM Screenshot](https://www.unrealbg.com/blazorcrm/blazorcrm.png)

## Tech stack

- .NET 10, ASP.NET Core, Blazor Server
- Entity Framework Core (Npgsql)
- ASP.NET Core Identity, JWT Bearer, Policy scheme (Cookie/JWT)
- MediatR 12 (see [MediatR version](#mediatr-version)), Quartz.NET, SignalR
- OpenTelemetry (OTLP)

## Quick start

### Prerequisites

- .NET 10 SDK (`global.json` selects the version)
- Node.js 22 (builds the Tailwind stylesheet)
- Docker (local PostgreSQL and the integration tests)

### First run

The repository contains no passwords or signing keys. Choose your own and keep them in
[user secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets), outside the working tree.

```bash
docker run -d --name blazorcrm-db -p 127.0.0.1:5432:5432 -e POSTGRES_PASSWORD="<db-password>" postgres:17-alpine

cd src/Presentation/Crm.Web
npm ci
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Database=blazor_crm;Username=postgres;Password=<db-password>"
dotnet user-secrets set "Seed:AdminPassword" "<admin-password>"
dotnet run --launch-profile https
```

Open https://localhost:7125 and sign in as `admin@local` with the password you chose. The database, the schema and
the demo data are created on the first start. `localhost` is the default tenant; other tenants are at
`https://<slug>.localhost:7125`.

### Configuration

| Setting | Purpose |
| --- | --- |
| `ConnectionStrings:DefaultConnection` | Npgsql connection string. Required. |
| `Jwt:Key`, `Jwt:Issuer`, `Jwt:Audience` | Token signing. The key is random per start in Development, required elsewhere (32 bytes or more). |
| `Jwt:AccessTokenMinutes` | Access token lifetime, 60 by default. |
| `Session:RevalidationSeconds` | How long an open page or hub connection may keep reading before its session is checked again: 5 to 300, 30 by default. See [When access ends](#when-access-ends). |
| `Tenancy:BaseDomain` | Tenants are served at `<slug>.<BaseDomain>`. |
| `Tenancy:DefaultTenantSlug`, `Tenancy:DefaultTenantName` | The tenant created on the first start. |
| `Seed:AdminEmail`, `Seed:AdminPassword`, `Seed:AdminRoles` | The first administrator. There is no default password. |
| `Seed:DemoData` | Adds synthetic demo data. On in Development. |
| `Database:AutoMigrate` | Applies migrations on startup. Always on in Development. |
| `Attachments:UploadsRootPath` | Private upload folder, `App_Data/attachments` by default. A folder inside `wwwroot` is refused. |
| `Attachments:MaxUploadBytes`, `Attachments:AllowedContentTypes` | Upload limits. |
| `RateLimiting:ApiPermitLimit`, `RateLimiting:AuthPermitLimit` | Requests per minute per user (60) and sign-in attempts per minute per address (10). |
| `ReverseProxy:KnownProxies`, `ReverseProxy:KnownNetworks`, `ReverseProxy:DirectTls` | Trusted proxy, see [ops.md](ops.md). |
| `Cors:AllowedOrigins` | Origins for the "maui" CORS policy. |
| `Quartz:SchemaSqlPath` | Optional path to the Quartz SQL script. |

Outside Development the application refuses to start while a required setting is missing or unsafe. The error lists the
setting names, never their values.

## Ops

See [ops.md](ops.md) for migration workflow and production guidance.

### Quartz schema (PostgreSQL)

Quartz uses a persistent store. On first startup the app checks for Quartz tables and, if missing, looks for a SQL script and applies it automatically.
Place the official Quartz PostgreSQL SQL script at one of:

- <contentRoot>/sql/quartz_postgres.sql
- <contentRoot>/quartz_postgres.sql
- or point to it via configuration: Quartz:SchemaSqlPath

### Worker (optional)

`dotnet run --project src/Background/Crm.Worker/Crm.Worker.csproj`

## Database and migrations

- DbContext: Crm.Infrastructure.Persistence.CrmDbContext
- Entities: Tenant, Company, Contact, Pipeline, Stage, Deal, Activity, TaskItem, Attachment, Team, UserTeam, RefreshToken, AuditEntry
- Company/Contact have Tags (List<string>) with a custom ValueComparer and string conversion
- Global TenantId filters on all tenant-owned tables
- Useful indexes for common queries (e.g., Deal: StageId/OwnerId/CompanyId/ContactId; Activity/TaskItem: RelatedId; etc.)
- Unified search matches with `ILIKE`. The tsvector columns and GIN indexes from migration 20260120000000_AddSearchVectors exist but the query does not use them yet.

Manual EF commands:

- Add migration: `dotnet ef migrations add <Name> -p src/Crm.Infrastructure -s src/Presentation/Crm.Web`
- Update DB (needs `CRM_DB_CONNECTION`): `dotnet ef database update -p src/Crm.Infrastructure -s src/Presentation/Crm.Web`

## Security and permissions

- Authentication: Cookie (web) and JWT (API). A policy scheme chooses based on Authorization header.
- Every page requires a signed-in user unless it is marked `[AllowAnonymous]` (see `Components/Pages/_Imports.razor`).
- Policies/Permissions: see Crm.Application.Security.Permissions and Program.cs. Hiding a button is not a check: `CrmDbContext.SaveChangesAsync` refuses every change to tenant data unless the user has the permission in the database at that moment. This covers pages, commands, API endpoints, imports, attachments and Kanban moves. A new kind of tenant data is refused until `TenantWritePermissions` names its permission. Only code that asks for a `SystemTenantProvider` context, such as seeding, writes without a user.
- Do not change tenant data with `ExecuteUpdate`, `ExecuteDelete` or raw SQL: they skip these checks.
- Roles: Admin/Manager/User (seeded). Roles are not stored per tenant, so **an account belongs to exactly one tenant**. An account with two `tenant` claims is refused in both. Someone who works in two tenants needs two accounts, and the public demo account must be a synthetic one that exists only in the demo tenant.
- Tenancy: the host selects the tenant. A cookie or token is accepted only on the host of the tenant it was issued for.
- Reads use global query filters. Writes pass `TenantWriteGuard`, which rejects foreign records, moving a record to another tenant, and links to records or users of another tenant.
- Every sign-in is a row in `UserSessions`. The cookie, the access tokens and the refresh tokens of that sign-in are valid only while it is.
- Protected API responses are not cached: there is no output cache, and they are sent with `Cache-Control: private, no-store`.
- Antiforgery: HTML form endpoints (/auth/login and /auth/logout) validate antiforgery tokens. The Blazor forms include <AntiforgeryToken /> inside the form body (not in <head>).

### When access ends

After a lost membership or role, a password change, a deleted account, a sign-out or a lockout set by an administrator:

| What | When it stops |
| --- | --- |
| Changing data, from any open page, token or cookie | At once. The database is asked for every change. |
| API requests and page loads with an issued cookie or access token | With the next request. |
| Refresh token | At once. A user who only lost a role keeps the session, with the current roles. |
| Reading in an open Blazor page | At most `Session:RevalidationSeconds` (30 by default) plus the time of one check. The page then asks to sign in again. |
| Notification hub connection | After the same interval, plus about a second. It must connect and authenticate again. |

A change that was already being saved when access ended may still complete.

Signing out ends the session of that browser, in all its tabs, or of that token (`/api/auth/logout`). Presenting a used
refresh token ends the session it belongs to. Neither affects the user's other devices; changing the password ends all of them.

Two cases to know:

- Failed passwords lock new sign-ins for five minutes but do not interrupt sessions that are already open. To block a user, set a lockout end far in the future.
- A lost membership or a lockout suspends sign-ins instead of deleting them: if it is taken back, those that have not expired work again. To end them for good, change the password as well.

## Performance notes

- List/search handlers now use DB-level paging and filtering to avoid in-memory scans.
- Added composite indexes for high-cardinality queries: (TenantId, CreatedAtUtc) on major tables, plus (TenantId, Name) for Company and (TenantId, Email) for Contact.

## API (v1) — endpoints and examples

All /api routes are protected and use CORS policy "maui" and fixed-window rate limiting (60 requests per minute and user; excess requests get 429). Use Bearer <accessToken> for protected routes.

Auth

- POST /api/auth/login — issue JWT + refresh token
- POST /api/auth/refresh — rotate refresh token
- POST /api/auth/logout — end the session of the presented token, with its refresh token

Example: login (JWT)

```bash
curl -X POST https://localhost:7125/api/auth/login \
  -H "Content-Type: application/json" \
  -d '{
    "userName": "admin@local",
    "password": "<admin-password>"
  }'
```

Response:

```json
{
  "accessToken": "eyJhbGciOi...",
  "refreshToken": "6cfd...",
  "expiresAtUtc": "2026-01-01T12:00:00Z"
}
```

Example: refresh

```bash
curl -X POST https://localhost:7125/api/auth/refresh \
  -H "Content-Type: application/json" \
  -d '{"refreshToken": "<refreshToken>"}'
```

Example: logout

```bash
curl -X POST https://localhost:7125/api/auth/logout \
  -H "Authorization: Bearer <accessToken>" \
  -H "Content-Type: application/json" \
  -d '{"refreshToken": "<refreshToken>"}'
```

Companies

- GET /api/companies — search/filter/sort/pagination

### Paging and sorting

All list/search endpoints and services use a shared paging model:

- Request: `page` (1-based), `pageSize` (max 200, clamped), `sortBy`, `sortDir` (`asc`/`desc`), `search` (optional)
- Response: `items`, `totalCount`, `page`, `pageSize`

Deterministic ordering is enforced by appending `Id` as a tie-breaker to every sort.

Supported sort keys (defaults shown):

- Companies: `Name` (asc), `Industry`, `CreatedAtUtc`
- Contacts: `LastName` (asc), `FirstName`, `Email`, `CreatedAtUtc`
- Deals: `Title` (asc), `Amount`, `Probability`, `CloseDate`, `CreatedAtUtc`
- Activities: `DueAt` (desc), `Status`, `Type`, `CreatedAtUtc`
- Tasks: `DueAt` (asc), `Priority`, `Status`, `Title`, `CreatedAtUtc`
- POST /api/companies — create
- PUT /api/companies/{id} — update
- DELETE /api/companies/{id} — delete
- GET /api/companies/industries — distinct industries

Example: list companies with filter/sort/paging

```bash
curl "https://localhost:7125/api/companies?search=soft&industry=SaaS&sortBy=Name&sortDir=asc&page=1&pageSize=10" \
  -H "Authorization: Bearer <accessToken>"
```

Response:

```json
{
  "items": [
    {
      "id": "...",
      "name": "Acme",
      "industry": "SaaS"
    }
  ],
  "totalCount": 1,
  "page": 1,
  "pageSize": 10
}
```

Example: create company

```bash
curl -X POST https://localhost:7125/api/companies \
  -H "Authorization: Bearer <accessToken>" \
  -H "Content-Type: application/json" \
  -d '{
    "name": "Contoso",
    "industry": "Manufacturing",
    "tags": ["partner","priority"]
  }'
```

Response: `"<new-company-guid>"`

Example: update company

```bash
curl -X PUT https://localhost:7125/api/companies/<id> \
  -H "Authorization: Bearer <accessToken>" \
  -H "Content-Type: application/json" \
  -d '{
    "id": "<id>",
    "name": "Contoso Ltd",
    "industry": "Manufacturing",
    "tags": ["partner"]
  }'
```

Contacts

- POST /api/contacts, PUT /api/contacts/{id}, DELETE /api/contacts/{id}

Deals

- POST /api/deals, PUT /api/deals/{id}, DELETE /api/deals/{id}

Activities

- POST /api/activities, PUT /api/activities/{id}, DELETE /api/activities/{id}

Tasks

- POST /api/tasks, PUT /api/tasks/{id}, DELETE /api/tasks/{id}

Attachments

- GET /attachments/{id} — download attachment (tenant members with the `Attachments.Read` permission)

Example: download attachment

```bash
curl -L "https://localhost:7125/attachments/<id>" \
  -H "Authorization: Bearer <accessToken>" -o file.bin
```

Health

- GET /health/live, GET /health/ready

Form login (web)

- POST /auth/login — Cookie sign-in for Blazor UI form

## Telemetry

- OpenTelemetry tracing and metrics (ASP.NET Core, HttpClient, EF Core) with OTLP exporter.
- Configure via standard env vars, e.g. `OTEL_EXPORTER_OTLP_ENDPOINT`.

## Files and attachments

- IAttachmentService with LocalFileStorage. Files are kept outside `wwwroot` and are only available through GET /attachments/{id}.
- Upgrading from a version that used `wwwroot/uploads`: move the content of that folder to `Attachments:UploadsRootPath`. The old address now returns 404.

## UI and safety

- Blazor components in src/Presentation/Crm.Web/Components and src/Presentation/Crm.UI
- Tightened CSP (no inline scripts), static assets from wwwroot
- Compression and output cache enabled

## Testing

- `dotnet test BlazorCrm.sln -c Release`
- The tests in `tests/Crm.Web.Tests/Postgres` run the application in its production configuration against a disposable PostgreSQL container, with two tenants. They need Docker and fail without it.
- `dotnet restore` audits direct and transitive packages. CI treats every advisory as an error.

## MediatR version

MediatR 13 and later is dual-licensed (RPL-1.5 or a commercial licence). This project uses 12.5.0, the last release
under Apache-2.0, so the repository can stay MIT-licensed without a licence key. That version gets no further updates.
MediatR is only used for `IRequest`, `IRequestHandler` and `IPipelineBehavior`; if 12.5.0 ever becomes a problem, replace it
with a source-generated MIT alternative or a small in-house dispatcher.

## Troubleshooting

- Missing Quartz tables: add/point to quartz_postgres.sql (see Quartz schema above)
- "Refusing to start in ...": fix the listed settings, see [ops.md](ops.md)
- DB connection: set ConnectionStrings:DefaultConnection in user secrets or the environment
- Build fails in `npm run build:css`: run `npm ci` in `src/Presentation/Crm.Web`
