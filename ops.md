# Ops notes

[deploy/README.md](deploy/README.md) has a ready package: Docker Compose and Caddy with the public demo and the private CRM as separate instances, backup, restore and rollback. This page explains the settings behind it.

## Database migrations

### Recommended production workflow

1. Apply migrations out-of-band (recommended):

- `dotnet Crm.Web.dll --migrate`

2. Start the app normally after migrations complete.
3. Keep `Database:AutoMigrate` set to `false` in production.

### Auto-migrate behavior

- Development/Test: auto-migrate enabled by default.
- Production: auto-migrate is disabled by default. To enable it explicitly, set:
  - `Database:AutoMigrate: true`

If the schema is missing or out of date in production and auto-migrate is disabled, the app still starts but the readiness check will be unhealthy.

### Migration runner mode

Run a one-off migration step during deploy:

- `dotnet Crm.Web.dll --migrate`

The database itself must already exist; the application creates it only in Development. Migrations and the application
use the same settings.

## Production configuration

Set these as environment variables or in a secret store, not in `appsettings.*.json`:

```bash
ASPNETCORE_ENVIRONMENT=Production
ConnectionStrings__DefaultConnection="Host=db;Database=crm;Username=crm_app;Password=<private>"
Jwt__Key="<output of: openssl rand -base64 48>"
Tenancy__BaseDomain="crm.example.org"
AllowedHosts="*.crm.example.org"
ReverseProxy__KnownNetworks="172.28.0.0/16"
Attachments__UploadsRootPath="/var/lib/blazorcrm/attachments"
Seed__AdminEmail="<admin email>"
Seed__AdminPassword="<private, 12 characters or more>"
```

`Seed:AdminPassword` is needed only for the first start; remove it afterwards. For an existing user, every start grants the seed roles and the default tenant again but never changes the password. To demote that user, remove `Seed:AdminEmail` first. The application refuses to start if that account belongs to another tenant.

The update that adds `UserSessions` ends all earlier sign-ins; users sign in once more. The update that binds sign-ins to the membership does the same.

The application refuses to start when:

- a required value is missing, is a known placeholder, or is a password that was published in this repository;
- `AllowedHosts` contains `*`, or the uploads folder is inside `wwwroot`;
- no trusted proxy is configured (set `ReverseProxy:DirectTls=true` only when Kestrel terminates TLS itself);
- `ASPNETCORE_FORWARDEDHEADERS_ENABLED` is set, because it trusts forwarded headers from everyone;
- `ASPNETCORE_ENVIRONMENT=Testing`, which exists only for the in-process test host.

### Before the first public start

- Passwords and keys that were ever published in this repository or its history are burned. Replace them everywhere they were used; deleting the file is not enough.
- Use a new database, or make sure that it holds no real data, before the public demo is switched on.
- Run exactly one instance, see [below](#data-on-disk-and-in-memory).

### Public demo

```bash
Demo__Enabled=true
Demo__TenantSlug="demo"             # https://demo.crm.example.org
Tenancy__DefaultTenantSlug="main"   # the private tenant of the administrator
```

- The two slugs must differ. `demo` is also the default of `Tenancy:DefaultTenantSlug`: on an existing database that uses it, choose another slug for the public demo instead of renaming the tenant.
- Leave `Seed:DemoData` off. It fills the private tenant with sample records, and the public demo does not need it.
- The demo sends nothing: there is no e-mail or other outside service behind it.
- One address can start 10 visits (`RateLimiting:AuthPermitLimit`) and make 300 requests (`RateLimiting:DemoPermitLimit`) per minute, and keep 20 pages open (`RateLimiting:DemoOpenPagesPerAddress`). All visitors together can keep 100 pages open (`RateLimiting:DemoOpenPages`). Further pages show their content, but are not interactive.
- `Demo__Sandbox__Enabled=true` gives every visitor a temporary workspace that can be changed. Only for an instance without real data: while it is on, **no other tenant of this instance can be changed**, also not by its administrator. The application refuses to start with limits out of range.
- Workspaces are deleted when the visitor leaves, by a job every minute, and at the start of the application: first the sessions end, then files, records and accounts go, and the row in `SandboxWorkspaces` last. An interrupted deletion continues at the next run. It never touches a tenant without such a row and a `sandbox-` slug.
- After `Demo__Sandbox__Enabled=false` and a restart all workspaces are deleted. To see how many are open: `SELECT count(*), min("ExpiresAtUtc") FROM "SandboxWorkspaces";`
- A backup of the demo database is not needed. If one is restored anyway, its workspaces have passed their end and are deleted at the start.
- A demo in the same process still shares memory and CPU with the private tenant. `deploy/` therefore runs it as an instance of its own with its own database.

### Caddy

Caddy terminates TLS and passes on the original host, which selects the tenant:

```caddyfile
*.crm.example.org {
	tls {
		dns <provider> {env.DNS_API_TOKEN}
	}
	reverse_proxy app:8080
}
```

- This example is for many tenants. A wildcard certificate needs a DNS challenge and a Caddy build with the DNS provider module. With a fixed set of tenants, list their host names instead; no module is needed then.
- `ReverseProxy:KnownNetworks` (or `KnownProxies`) must cover only the network Caddy connects from. `X-Forwarded-For` and `X-Forwarded-Proto` are ignored from any other address. If the setting is wrong, every page redirects to itself and all clients share one sign-in limit.
- Do not publish the application port. Only Caddy should reach it.
- `/health/live` and `/health/ready` have no request limit, and the second one asks the database. Do not let the proxy pass them on from outside.
- They work over plain HTTP and need no tenant, but the `Host` header must match `AllowedHosts`: `curl -H "Host: health.crm.example.org" http://localhost:8080/health/ready`.

### Data on disk and in memory

- Back up the uploads folder together with the database.
- The Data Protection keys that encrypt cookies are stored unencrypted in the `DataProtectionKeys` table. Treat database backups as secrets.
- Notifications, rate limits and the cache live in the memory of one process. Run a single instance.

### Old sign-ins

Sessions of demo visitors are deleted when they expire. Other rows in `UserSessions`, `RefreshTokens` and `AuditEntries` are kept until you delete them:

```sql
DELETE FROM "RefreshTokens" WHERE "ExpiresAtUtc" < now() - interval '30 days';
DELETE FROM "UserSessions" WHERE "RevokedAtUtc" < now() - interval '30 days';
```

These statements never end a sign-in that still works. Rows of sign-ins that simply ran out have no `RevokedAtUtc` and stay; deleting such a row by its age (`CreatedAtUtc`) also signs that user out if the sign-in is still in use.
