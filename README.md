# BlazorCRM

A compact multi-tenant CRM built with Blazor Server, .NET 10 and PostgreSQL: companies, contacts, a sales pipeline, tasks and activities, for desktop and phone.

### [▶ Try the live demo: crm.unrealbg.com](https://crm.unrealbg.com)

No sign-up. **Try demo** opens a workspace of your own, filled with invented data. Change anything in it; it is deleted after 60 minutes or when you leave. **Just look around** opens the same data read-only.

![Dashboard with won deals by month, open pipeline, win rate and the next tasks](docs/screenshots/dashboard.webp)

## What it does

- **Dashboard**: won deals by month, win rate, open and weighted pipeline, tasks that are due.
- **Pipeline board**: drag a deal to another stage, or use its **Move** button.
- **Contacts and companies**: search, sort, tags, and a detail page with the deals, activities, tasks and files of a record.
- **Tasks and activities**: filter by status, priority and owner; overdue items stand out.
- **Search from any page** with <kbd>Ctrl</kbd> <kbd>K</kbd>, notifications in the app, light and dark theme.
- **REST API** with JWT access tokens and rotating refresh tokens.

![Pipeline board with 37 deals in the stages New, Qualified, Proposal, Won and Lost](docs/screenshots/pipeline.webp)

<table>
  <tr>
    <td width="50%"><img src="docs/screenshots/contacts.webp" alt="Contact list with company, e-mail, phone number and tags"></td>
    <td width="50%"><img src="docs/screenshots/company-detail.webp" alt="Company page with its activities, tasks, deals, contacts and files"></td>
  </tr>
  <tr>
    <td align="center">Contacts</td>
    <td align="center">Everything about one company</td>
  </tr>
  <tr>
    <td width="50%"><img src="docs/screenshots/tasks.webp" alt="Task list with due date, priority, status and owner, filters above it"></td>
    <td width="50%" align="center"><img src="docs/screenshots/phone-dashboard-dark.webp" width="30%" alt="Dashboard on a phone in the dark theme"> <img src="docs/screenshots/phone-pipeline-dark.webp" width="30%" alt="Pipeline on a phone in the dark theme"></td>
  </tr>
  <tr>
    <td align="center">Tasks</td>
    <td align="center">On a phone, dark theme</td>
  </tr>
</table>

The screenshots were taken in a workspace of the live demo. All people and companies in them are invented.

## How it is built

| Area | Technology |
| --- | --- |
| Interface | Blazor Server, one hand-written stylesheet plus Tailwind utilities, no component library |
| Application | ASP.NET Core on .NET 10, CQRS with MediatR, minimal APIs |
| Data | PostgreSQL, Entity Framework Core (Npgsql) |
| Identity | ASP.NET Core Identity; cookie for the web, JWT for the API; roles Admin, Manager and User |
| Background and live updates | Quartz.NET with a persistent store, SignalR |
| Telemetry | OpenTelemetry traces and metrics, OTLP exporter |
| Delivery | Docker Compose and Caddy; GitHub Actions builds, tests and audits the packages |

```mermaid
flowchart LR
  Browser --> Web["Crm.Web<br/>Blazor pages, API, SignalR hub"]
  Web --> UI["Crm.UI<br/>shared components"]
  Web --> App["Crm.Application<br/>commands, queries, permissions"]
  Web --> Infra["Crm.Infrastructure<br/>EF Core, Identity, jobs, files"]
  Infra --> App
  App --> Domain["Crm.Domain"]
  Infra --> DB[(PostgreSQL)]
```

Points of interest in the code:

- **Tenant isolation on every read and write.** The host name selects the tenant, query filters limit reads, and a guard in `SaveChangesAsync` refuses foreign records and links to them.
- **Permissions are checked where data is saved**, against the database at that moment. Hiding a button is only a courtesy.
- **Sessions can be revoked.** Every sign-in is a database row; cookies and tokens are valid only while it is. See [when access ends](docs/security.md#when-access-ends).
- **Each demo visitor is an ordinary tenant with an end time**, so the demo uses the same isolation as the CRM. See [the demo and its limits](docs/demo.md).
- **Tests run the application in its production configuration** against a disposable PostgreSQL container, with two tenants and the public demo.

<details>
<summary>Folders</summary>

- `src/Crm.Domain`: domain models and enums
- `src/Crm.Application`: commands and queries, interfaces, validation, permissions
- `src/Crm.Infrastructure`: DbContext, migrations, Identity, services, Quartz jobs, SignalR hub
- `src/Contracts/Crm.Contracts`: types shared between the projects
- `src/Presentation/Crm.Web`: Blazor Server application and API
- `src/Presentation/Crm.UI`: shared Blazor components
- `src/Background/Crm.Worker`: empty .NET Worker as a starting point; the scheduled jobs run in `Crm.Web`
- `tests`: test projects
- `deploy`: Docker Compose and Caddy package

</details>

## Quick start

You need the .NET 10 SDK (`global.json` selects the version), Node.js 22 (builds the stylesheet) and Docker (PostgreSQL and the integration tests).

The repository contains no default passwords or signing keys. Choose your own and keep them in
[user secrets](https://learn.microsoft.com/aspnet/core/security/app-secrets), outside the working tree.

```bash
git clone https://github.com/unrealbg/blazor-crm.git
cd blazor-crm

docker run -d --name blazorcrm-db -p 127.0.0.1:5432:5432 -e POSTGRES_PASSWORD="<db-password>" postgres:17-alpine

cd src/Presentation/Crm.Web
npm ci
dotnet user-secrets set "ConnectionStrings:DefaultConnection" "Host=localhost;Database=blazor_crm;Username=postgres;Password=<db-password>"
dotnet user-secrets set "Seed:AdminPassword" "<admin-password>"
dotnet run --launch-profile https
```

Open https://localhost:7125 and sign in as `admin@local` with the password you chose. The first start creates the database, the schema and
the sample data. `localhost` is the default tenant; other tenants are at `https://<slug>.localhost:7125`, and a local copy of the public
demo is at https://showcase.dev.localhost:7125 (read-only unless you set `Demo:Sandbox:Enabled=true`).

Run the tests from the root of the repository, with Docker running:

```bash
dotnet test BlazorCrm.sln -c Release
```

## Deployment

[deploy/README.md](deploy/README.md) describes the Docker Compose and Caddy package: the public demo and a private CRM as separate
instances, or [the demo alone](deploy/README.md#demo-only) behind a Caddy that the server already has, with backup, restore and update.
[ops.md](ops.md) explains the production settings and the migrations. **Replace every password and key that was ever published in this
repository or its history before you go online**; the package creates new ones.

## Limitations

The live demo:

- is a showcase, not a service: there is no guarantee that it is available, and nothing in it is kept. **Do not enter real personal data.**
- limits a workspace to 500 records, 2,000 changes and 20 files (2 MB each, 10 MB together), and the number of workspaces at one time. When none is free, the read-only tour still works.
- has no e-mail, SMS, webhooks or other outside connections, no management of users and roles, and no API tokens.

The project:

- is a portfolio project, not a finished product. There are no pages for managing users, changing a password or creating a pipeline.
- does not detect concurrent edits: if two people change the same record, the last save wins.
- keeps notifications in memory, so a restart clears them.
- gives an account access to exactly one tenant.

## Documentation

| Page | Content |
| --- | --- |
| [docs/configuration.md](docs/configuration.md) | All settings, Quartz schema, telemetry, file storage |
| [docs/security.md](docs/security.md) | Authentication, tenancy, permissions, when access ends |
| [docs/api.md](docs/api.md) | Endpoints with examples, paging and sorting |
| [docs/demo.md](docs/demo.md) | How the public demo and its workspaces work |
| [docs/development.md](docs/development.md) | Migrations, tests, MediatR version, troubleshooting |
| [docs/ui.md](docs/ui.md), [docs/NOTIFICATIONS.md](docs/NOTIFICATIONS.md) | Interface conventions, notifications |
| [deploy/README.md](deploy/README.md), [ops.md](ops.md) | Deployment and operation |

## License

[MIT](LICENSE.txt)
