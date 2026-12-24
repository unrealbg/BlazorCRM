# Configuration

| Setting | Purpose |
| --- | --- |
| `ConnectionStrings:DefaultConnection` | Npgsql connection string. Required. |
| `Jwt:Key`, `Jwt:Issuer`, `Jwt:Audience` | Token signing. The key is random per start in Development, required elsewhere (32 bytes or more). |
| `Jwt:AccessTokenMinutes` | Access token lifetime, 60 by default. |
| `Session:RevalidationSeconds` | How long an open page or hub connection may keep reading before its session is checked again: 5 to 300, 30 by default. See [When access ends](security.md#when-access-ends). |
| `Tenancy:BaseDomain` | Tenants are served at `<slug>.<BaseDomain>`. |
| `Tenancy:DefaultTenantSlug`, `Tenancy:DefaultTenantName` | The tenant created on the first start. |
| `Seed:AdminEmail`, `Seed:AdminPassword`, `Seed:AdminRoles` | The first administrator. There is no default password. |
| `Seed:DemoData` | Adds the synthetic sample data to the default tenant while it is empty. On in Development. |
| `Demo:Enabled`, `Demo:TenantSlug` | The [public demo](demo.md) and its host. Off by default, on in Development; `showcase`. |
| `Demo:Sandbox:Enabled` | Temporary workspaces for visitors of the public demo. Off by default everywhere; has no effect without `Demo:Enabled`. |
| `Demo:Sandbox:LifetimeMinutes`, `Demo:Sandbox:MaxWorkspaces`, `Demo:Sandbox:MaxWorkspacesPerAddress` | 60, 20 and 5. |
| `Demo:Sandbox:MaxRecords`, `:MaxChanges`, `:MaxFiles`, `:MaxFileBytes`, `:MaxTotalFileBytes`, `:MaxTextLength` | Limits of one workspace: 500, 2000, 20, 2 MB, 10 MB, 2000. |
| `RateLimiting:SandboxPermitLimit` | New workspaces per hour for one address (10). |
| `Database:AutoMigrate` | Applies migrations on startup. Always on in Development. |
| `Attachments:UploadsRootPath` | Private upload folder, `App_Data/attachments` by default. A folder inside `wwwroot` is refused. |
| `Attachments:MaxUploadBytes`, `Attachments:AllowedContentTypes` | Upload limits. |
| `RateLimiting:DemoOpenPagesPerAddress`, `RateLimiting:DemoOpenPages` | Open pages of the public demo for one address (20) and in total (100). |
| `RateLimiting:ApiPermitLimit`, `RateLimiting:AuthPermitLimit`, `RateLimiting:DemoPermitLimit` | API requests per minute per user (60), sign-in attempts per minute per address (10), and all requests to the public demo per minute per address (300). |
| `ReverseProxy:KnownProxies`, `ReverseProxy:KnownNetworks`, `ReverseProxy:DirectTls` | Trusted proxy, see [ops.md](../ops.md). |
| `Cors:AllowedOrigins` | Origins for the "maui" CORS policy. |
| `Quartz:SchemaSqlPath` | Optional path to the Quartz SQL script. |

Outside Development the application refuses to start while a required setting is missing or unsafe. The error lists the
setting names, never their values.

## Quartz schema (PostgreSQL)

Quartz uses a persistent store. On first startup the app checks for Quartz tables and, if missing, looks for a SQL script and applies it automatically.
Place the official Quartz PostgreSQL SQL script at one of:

- `<contentRoot>/sql/quartz_postgres.sql`
- `<contentRoot>/quartz_postgres.sql`
- or point to it via configuration: Quartz:SchemaSqlPath

## Telemetry

- OpenTelemetry tracing and metrics (ASP.NET Core, HttpClient, EF Core) with OTLP exporter.
- Configure via standard env vars, e.g. `OTEL_EXPORTER_OTLP_ENDPOINT`.

## Files and attachments

- IAttachmentService with LocalFileStorage. Files are kept outside `wwwroot` and are only available through GET /attachments/{id}.
- Upgrading from a version that used `wwwroot/uploads`: move the content of that folder to `Attachments:UploadsRootPath`. The old address now returns 404.
