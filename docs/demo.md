# Public demo

The running example is https://crm.unrealbg.com. `deploy/` contains the package for a server of your own, see [Demo only](../deploy/README.md#demo-only).

With `Demo:Enabled=true` the host `<Demo:TenantSlug>.<Tenancy:BaseDomain>` shows a landing page with a **Try demo** button.

It has two levels:

- **Read-only tour** (always): the shared sample data. With temporary workspaces on, its button says **Just look around**.
- **Temporary workspaces** (`Demo:Sandbox:Enabled=true`, off by default, also in Development): **Try demo** creates a tenant for this visitor alone, with a copy of the sample data. Everything the CRM does works there.

## Read-only tour

- Every visitor gets a separate session of up to eight hours. There is no sign-up, and the account behind it has no password, so the demo has no credentials to publish.
- The demo tenant has a fixed identifier, and `MutationAuthorizer` refuses every change to it, whatever role the account has. The interface also leaves out the edit controls, but nothing depends on that.
- The data is invented: 14 companies, 25 contacts, 37 deals, 20 activities and 16 tasks, with `.example` addresses and `555-01xx` phone numbers. Every start and a job at 00:05 UTC bring the same records back and move their dates, so the dashboard stays current. Nothing is added twice.
- The administrator works in another tenant, on another host. The application refuses to start if both have the same slug.
- Switching the demo off ends all visits at the next start. The data stays.

## Temporary workspaces

- A workspace lives 60 minutes from its start, whatever the visitor does. A bar shows the time left, with links to start over and to leave. Both delete the workspace at once, and starting over keeps the old one if no new one can be created; otherwise a job does so within about a minute after the end. A restart does not extend it.
- The server creates the tenant, its accounts and the session. No identifier comes from the visitor, no account has a password, and the API issues no tokens to them. The visitor is a Manager in this one tenant.
- Every write checks the session, the owner and the end of the workspace in the database, and holds a lock on the workspace while it saves. Changes of one workspace are saved one after another and wait without a database connection, so one visitor cannot take the connections of the others. Query filters check the end on every read. The template stays read-only by its fixed identifier, and with workspaces on, no other tenant of the instance can be changed either.
- Limits per workspace: 500 records with the sample data, 2,000 changes, 20 files of up to 2 MB and 10 MB together, 2,000 characters per text. Per instance: 20 workspaces, 5 of them for one address, 10 starts per hour and address. Whoever reaches a limit gets a message and keeps the workspace. When no place is free, the read-only tour is offered.
- Not in the demo: e-mail, SMS, webhooks and other outside connections, users and roles, API tokens. The page Settings says so.
- **Use it only in an instance without real data.** `deploy/` runs the demo with a database, network and keys of its own.

## Why this model

A workspace is an ordinary tenant plus one row in `SandboxWorkspaces`, so it uses the isolation that the CRM has anyway and needs no further service. A database or container per visitor would separate more strongly, but it takes seconds and tens of megabytes per visit. One shared workspace that is reset now and then would show visitors what others typed.
