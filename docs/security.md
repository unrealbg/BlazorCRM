# Security and permissions

- Authentication: Cookie (web) and JWT (API). A policy scheme chooses based on Authorization header.
- Every page requires a signed-in user unless it is marked `[AllowAnonymous]` (see `Components/Pages/_Imports.razor`).
- Policies/Permissions: see Crm.Application.Security.Permissions and Program.cs. Hiding a button is not a check: `CrmDbContext.SaveChangesAsync` refuses every change to tenant data unless the user has the permission in the database at that moment. This covers pages, commands, API endpoints, imports, attachments and Kanban moves. A new kind of tenant data is refused until `TenantWritePermissions` names its permission. Only the three seeders write without a user, through a `SystemTenantProvider` context. It is not registered in the container, and a test fails if other code starts to use it.
- Do not change tenant data with `ExecuteUpdate`, `ExecuteDelete` or raw SQL: they skip these checks.
- Roles: Admin/Manager/User (seeded). Roles are not stored per tenant, so **an account belongs to exactly one tenant**. An account with two `tenant` claims is refused in both. Someone who works in two tenants needs two accounts.
- Tenancy: the host selects the tenant. A cookie or token is accepted only on the host of the tenant it was issued for.
- Reads use global query filters. Writes pass `TenantWriteGuard`, which rejects foreign records, moving a record to another tenant, and links to records or users of another tenant.
- Every sign-in is a row in `UserSessions`. The cookie, the access tokens and the refresh tokens of that sign-in are valid only while it is.
- Protected API responses are not cached: there is no output cache, and they are sent with `Cache-Control: private, no-store`.
- Antiforgery: HTML form endpoints (/auth/login, /auth/demo, /auth/sandbox and /auth/logout) validate antiforgery tokens. The Blazor forms include `<AntiforgeryToken />` inside the form body (not in `<head>`).

## When access ends

After a lost membership or role, a password change, a deleted account, a sign-out or a lockout set by an administrator:

| What | When it stops |
| --- | --- |
| Changing data, from any open page, token or cookie | At once. The database is asked for every change. |
| API requests and page loads with an issued cookie or access token | With the next request. |
| Refresh token | At once. A user who only lost a role keeps the session, with the current roles. |
| Reading in an open Blazor page | At most `Session:RevalidationSeconds` (30 by default) plus the time of one check. The page then asks to sign in again. |
| Notification hub connection | After the same interval, plus about a second. It must connect and authenticate again. |

The permission is read just before a change is saved. A change that has passed that check when access ends may still complete; the next one is refused.

Signing out ends the session of that browser, in all its tabs, or of that token (`/api/auth/logout`). Presenting a used
refresh token ends the session it belongs to. Neither affects the user's other devices; changing the password ends all of them.

Two cases to know:

- Five failed passwords lock new sign-ins for five minutes but do not interrupt sessions that are already open. To block a user, set a lockout end far in the future.
- A lost membership ends its sign-ins for good. Someone who is added again has to sign in again. A lockout only suspends them: when it is lifted, those that have not expired work again. To end them for good, change the password as well.

A sign-in is bound to the row of the `tenant` claim that made the user a member. To change a membership, delete the row and add a new one; never `UPDATE` it with SQL.
