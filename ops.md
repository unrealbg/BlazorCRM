# Ops notes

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

The update that adds `UserSessions` ends all earlier sign-ins; users sign in once more. Rows of old sessions are kept. Deleting a row ends that sign-in, so rows older than the sign-ins you want to keep can be deleted at any time.

The application refuses to start when:

- a required value is missing, is a known placeholder, or is a password that was published in this repository;
- `AllowedHosts` contains `*`, or the uploads folder is inside `wwwroot`;
- no trusted proxy is configured (set `ReverseProxy:DirectTls=true` only when Kestrel terminates TLS itself);
- `ASPNETCORE_FORWARDEDHEADERS_ENABLED` is set, because it trusts forwarded headers from everyone;
- `ASPNETCORE_ENVIRONMENT=Testing`, which exists only for the in-process test host.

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

- A wildcard certificate needs a DNS challenge and a Caddy build with the DNS provider module. With a fixed set of tenants, list their host names instead; no module is needed then.
- `ReverseProxy:KnownNetworks` (or `KnownProxies`) must cover only the network Caddy connects from. `X-Forwarded-For` and `X-Forwarded-Proto` are ignored from any other address. If the setting is wrong, every page redirects to itself and all clients share one sign-in limit.
- Do not publish the application port. Only Caddy should reach it.
- `/health/live` and `/health/ready` work over plain HTTP and need no tenant, but the `Host` header must match `AllowedHosts`: `curl -H "Host: health.crm.example.org" http://localhost:8080/health/ready`.

### Data on disk and in memory

- Back up the uploads folder together with the database.
- The Data Protection keys that encrypt cookies are stored unencrypted in the `DataProtectionKeys` table. Treat database backups as secrets.
- Notifications and rate limits live in the memory of one process. Run a single instance.
