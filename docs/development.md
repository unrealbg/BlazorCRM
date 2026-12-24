# Development notes

## Database and migrations

- DbContext: Crm.Infrastructure.Persistence.CrmDbContext
- Entities: Tenant, Company, Contact, Pipeline, Stage, Deal, Activity, TaskItem, Attachment, Team, UserTeam, RefreshToken, AuditEntry
- Company/Contact have Tags (`List<string>`) with a custom ValueComparer and string conversion
- Global TenantId filters on all tenant-owned tables
- Useful indexes for common queries (e.g., Deal: StageId/OwnerId/CompanyId/ContactId; Activity/TaskItem: RelatedId; etc.)
- Unified search matches with `ILIKE`. The tsvector columns and GIN indexes from migration 20260120000000_AddSearchVectors exist but the query does not use them yet.

Manual EF commands:

- Add migration: `dotnet ef migrations add <Name> -p src/Crm.Infrastructure -s src/Presentation/Crm.Web`
- Update DB (needs `CRM_DB_CONNECTION`): `dotnet ef database update -p src/Crm.Infrastructure -s src/Presentation/Crm.Web`

## Performance notes

- List/search handlers now use DB-level paging and filtering to avoid in-memory scans.
- Added composite indexes for high-cardinality queries: (TenantId, CreatedAtUtc) on major tables, plus (TenantId, Name) for Company and (TenantId, Email) for Contact.

## Tests

- `dotnet test BlazorCrm.sln -c Release`
- The tests in `tests/Crm.Web.Tests/Postgres` run the application in its production configuration against a disposable PostgreSQL container, with two tenants and the public demo. They need Docker and fail without it.
- `dotnet restore` audits direct and transitive packages. CI treats every advisory as an error.

## MediatR version

MediatR 13 and later is dual-licensed (RPL-1.5 or a commercial licence). This project uses 12.5.0, the last release
under Apache-2.0, so the repository can stay MIT-licensed without a licence key. That version gets no further updates.
MediatR is only used for `IRequest`, `IRequestHandler` and `IPipelineBehavior`; if 12.5.0 ever becomes a problem, replace it
with a source-generated MIT alternative or a small in-house dispatcher.

## Troubleshooting

- Missing Quartz tables: add/point to quartz_postgres.sql (see [Quartz schema](configuration.md#quartz-schema-postgresql))
- "Refusing to start in ...": fix the listed settings, see [ops.md](../ops.md)
- DB connection: set ConnectionStrings:DefaultConnection in user secrets or the environment
- Build fails in `npm run build:css`: run `npm ci` in `src/Presentation/Crm.Web`
