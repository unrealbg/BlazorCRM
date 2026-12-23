namespace Crm.Infrastructure.Sandbox
{
    using System.Diagnostics.CodeAnalysis;
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Files;
    using Crm.Application.Notifications;
    using Crm.Domain.Common;
    using Crm.Domain.Entities;
    using Crm.Infrastructure.Multitenancy;
    using Crm.Infrastructure.Persistence;
    using Crm.Infrastructure.Seeding;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;

    public enum SandboxRefusal
    {
        None,
        Full,
        TooManyForAddress
    }

    public sealed record SandboxStart(SandboxRefusal Refusal, IdentityUser? Visitor = null, TenantContext? Tenant = null, DateTime ExpiresAtUtc = default)
    {
        [MemberNotNullWhen(true, nameof(Visitor), nameof(Tenant))]
        public bool Succeeded => Refusal == SandboxRefusal.None;
    }

    /// <summary>
    /// Creates temporary demo workspaces and deletes them. A workspace is a tenant with accounts and records of its
    /// own, so the tenant boundary that separates customers also separates visitors.
    /// </summary>
    public sealed class SandboxWorkspaceService
    {
        private const string TenantName = "Demo workspace";

        // Visitors manage business data like a manager does. They get no administrator role.
        private const string VisitorRole = "MANAGER";

        // Any constant will do: it only has to be the same for everyone who creates a workspace.
        private const long AllocationLock = 0x53414E44_424F5801;

        private readonly DbContextOptions<CrmDbContext> _options;
        private readonly SandboxOptions _limits;
        private readonly IFileStorage _files;
        private readonly INotificationService _notifications;
        private readonly ILogger<SandboxWorkspaceService> _logger;

        public SandboxWorkspaceService(
            DbContextOptions<CrmDbContext> options,
            IOptions<DemoOptions> demo,
            IFileStorage files,
            INotificationService notifications,
            ILogger<SandboxWorkspaceService> logger)
        {
            _options = options;
            _limits = demo.Value.Sandbox;
            _files = files;
            _notifications = notifications;
            _logger = logger;
        }

        /// <param name="clientKey">Identifies the address of the visitor without revealing it.</param>
        /// <param name="replaced">The workspace this visitor gives up for the new one. It stays open if there is no new one.</param>
        public async Task<SandboxStart> StartAsync(string clientKey, (Guid TenantId, string UserId)? replaced = null, CancellationToken ct = default)
        {
            var result = await TryStartAsync(clientKey, replaced, ct);
            if (result.Refusal == SandboxRefusal.Full)
            {
                // Finished workspaces may still be waiting for the next cleanup.
                await CleanUpAsync(everything: false, ct);
                result = await TryStartAsync(clientKey, replaced, ct);
            }

            if (result.Succeeded)
            {
                if (replaced is { } old)
                {
                    await EndAsync(old.TenantId, old.UserId, ct);
                }

                await _notifications.PublishAsync(
                    result.Tenant.TenantId,
                    result.Visitor.Id,
                    "Welcome to your demo workspace",
                    "Everything here is sample data that only you can see. Create, change and delete whatever you like.",
                    ct: ct);
            }

            return result;
        }

        /// <summary>Ends the workspace of a visitor who leaves, and deletes it.</summary>
        public async Task EndAsync(Guid tenantId, string userId, CancellationToken ct = default)
        {
            await using var db = CreateContext(tenantId);
            if (await db.SandboxWorkspaces.AnyAsync(w => w.TenantId == tenantId && w.UserId == userId, ct))
            {
                await TryRemoveAsync(tenantId, ct);
            }
        }

        /// <summary>
        /// Deletes the workspaces that have ended or expired, or all of them, and files without a workspace.
        /// It can be repeated and interrupted at any point: what is left is picked up by the next run.
        /// </summary>
        public async Task CleanUpAsync(bool everything, CancellationToken ct = default)
        {
            // The folders first: a folder in this list belongs to a workspace that was already stored.
            IReadOnlyList<string> folders = [];
            await TryAsync(
                () =>
                {
                    folders = _files.GetFolders();
                    return Task.CompletedTask;
                },
                "The folders of the attachments");
            await using var db = CreateContext();
            var now = DateTime.UtcNow;
            var finished = await db.SandboxWorkspaces.AsNoTracking()
                .Where(w => everything || w.EndedAtUtc != null || w.ExpiresAtUtc <= now)
                .Select(w => w.TenantId)
                .ToListAsync(ct);
            foreach (var tenantId in finished)
            {
                await TryRemoveAsync(tenantId, ct);
            }

            foreach (var folder in folders)
            {
                if (folder.StartsWith(SandboxWorkspace.SlugPrefix, StringComparison.Ordinal)
                    && Guid.TryParseExact(folder[SandboxWorkspace.SlugPrefix.Length..], "N", out var tenantId)
                    && folder == SandboxWorkspace.SlugFor(tenantId)
                    && !await db.SandboxWorkspaces.AnyAsync(w => w.TenantId == tenantId, ct)
                    && !await db.Tenants.AnyAsync(t => t.Id == tenantId || t.Slug == folder, ct))
                {
                    await TryAsync(() => _files.DeleteFolderAsync(folder, ct), folder);
                }
            }
        }

        private async Task<SandboxStart> TryStartAsync(string clientKey, (Guid TenantId, string UserId)? replaced, CancellationToken ct)
        {
            var tenantId = Guid.NewGuid();
            var now = DateTime.UtcNow;
            await using var db = CreateContext(tenantId);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);

            // One at a time, so that simultaneous visitors cannot pass the limits together.
            await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({AllocationLock})", ct);

            // The new workspace takes the place of the old one. A refusal below undoes this.
            var freed = replaced is { } old
                && await db.SandboxWorkspaces.Where(w => w.TenantId == old.TenantId && w.UserId == old.UserId && w.EndedAtUtc == null)
                    .ExecuteUpdateAsync(s => s.SetProperty(w => w.EndedAtUtc, now), ct) == 1 ? 1 : 0;

            // Every other row counts, not only the open ones: if cleanup ever fails, the database still cannot grow.
            if (await db.SandboxWorkspaces.CountAsync(ct) - freed >= _limits.MaxWorkspaces)
            {
                return new SandboxStart(SandboxRefusal.Full);
            }

            if (await db.SandboxWorkspaces.CountAsync(w => w.ClientKey == clientKey && w.EndedAtUtc == null && w.ExpiresAtUtc > now, ct) >= _limits.MaxWorkspacesPerAddress)
            {
                return new SandboxStart(SandboxRefusal.TooManyForAddress);
            }

            var tenant = new TenantContext(tenantId, SandboxWorkspace.SlugFor(tenantId), TenantName);
            var visitor = AddUser(db, tenant, "visitor", "Demo visitor");
            var owners = new List<Guid> { Guid.Parse(visitor.Id) };
            owners.AddRange(PublicDemo.Colleagues.Take(2).Select(c => Guid.Parse(AddUser(db, tenant, c.Key, c.Name).Id)));

            var role = await db.Roles.AsNoTracking().SingleAsync(r => r.NormalizedName == VisitorRole, ct);
            db.UserRoles.Add(new IdentityUserRole<string> { UserId = visitor.Id, RoleId = role.Id });
            db.Tenants.Add(new Tenant { Id = tenantId, Name = tenant.TenantName, Slug = tenant.TenantSlug });
            db.SandboxWorkspaces.Add(new SandboxWorkspace
            {
                TenantId = tenantId,
                UserId = visitor.Id,
                CreatedAtUtc = now,
                ExpiresAtUtc = now + _limits.Lifetime,
                ClientKey = clientKey
            });
            await db.SaveChangesAsync(ct);

            // The records refer to their owners, so these have to be stored before.
            db.AddRange(DemoDataSet.Create(tenantId, now, owners));
            await db.SaveChangesAsync(ct);
            await db.AuditEntries.Where(a => a.TenantId == tenantId || a.EntityId == tenantId.ToString()).ExecuteDeleteAsync(ct);
            await transaction.CommitAsync(ct);

            _logger.LogInformation("Demo workspace {TenantId} created; it expires at {ExpiresAtUtc:O}.", tenantId, now + _limits.Lifetime);
            return new SandboxStart(SandboxRefusal.None, visitor, tenant, now + _limits.Lifetime);
        }

        private static IdentityUser AddUser(CrmDbContext db, TenantContext tenant, string key, string name)
        {
            // Without a password nobody can sign in to these accounts; the session of the visitor is started by the server.
            var email = $"{key}.{tenant.TenantId:N}{SandboxWorkspace.EmailDomain}";
            var user = new IdentityUser
            {
                UserName = email,
                NormalizedUserName = email.ToUpperInvariant(),
                Email = email,
                NormalizedEmail = email.ToUpperInvariant()
            };
            db.Users.Add(user);
            db.UserClaims.AddRange(
                new IdentityUserClaim<string> { UserId = user.Id, ClaimType = TenantClaims.TenantId, ClaimValue = tenant.TenantId.ToString() },
                new IdentityUserClaim<string> { UserId = user.Id, ClaimType = TenantClaims.TenantSlug, ClaimValue = tenant.TenantSlug },
                new IdentityUserClaim<string> { UserId = user.Id, ClaimType = TenantClaims.DisplayName, ClaimValue = name });
            return user;
        }

        private Task TryRemoveAsync(Guid tenantId, CancellationToken ct) => TryAsync(() => RemoveAsync(tenantId, ct), $"Workspace {tenantId}");

        /// <summary>What ended is closed already. One thing that cannot be deleted must not keep the others from it, or the application from starting.</summary>
        private async Task TryAsync(Func<Task> action, string subject)
        {
            try
            {
                await action();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "Cleanup of the demo failed for: {Subject}. The next run tries again.", subject);
            }
        }

        private async Task RemoveAsync(Guid tenantId, CancellationToken ct)
        {
            await using var db = CreateContext(tenantId);
            var slug = SandboxWorkspace.SlugFor(tenantId);
            if (tenantId == DemoTenant.Id || await db.Tenants.AnyAsync(t => t.Id == tenantId && t.Slug != slug, ct))
            {
                throw new InvalidOperationException("The tenant is not a demo workspace.");
            }

            // Close it first. This waits for a change that is being saved, and every later one is refused.
            var now = DateTime.UtcNow;
            var workspace = db.SandboxWorkspaces.Where(w => w.TenantId == tenantId);
            await workspace.Where(w => w.EndedAtUtc == null).ExecuteUpdateAsync(s => s.SetProperty(w => w.EndedAtUtc, now), ct);
            if (!await workspace.AnyAsync(ct))
            {
                return;
            }

            await db.RefreshTokens.Where(t => t.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await db.UserSessions.Where(s => s.TenantId == tenantId).ExecuteDeleteAsync(ct);
            await _files.DeleteFolderAsync(slug, ct);

            await using (var transaction = await db.Database.BeginTransactionAsync(ct))
            {
                await DeleteAsync<Attachment>();
                await DeleteAsync<Activity>();
                await DeleteAsync<TaskItem>();
                await DeleteAsync<Deal>();
                await DeleteAsync<Stage>();
                await DeleteAsync<Pipeline>();
                await DeleteAsync<Contact>();
                await DeleteAsync<Company>();
                await db.AuditEntries.Where(a => a.TenantId == tenantId).ExecuteDeleteAsync(ct);

                // Their claims and roles go with them.
                var member = tenantId.ToString();
                await db.Users
                    .Where(u => u.Email!.EndsWith(SandboxWorkspace.EmailDomain)
                        && db.UserClaims.Any(c => c.UserId == u.Id && c.ClaimType == TenantClaims.TenantId && c.ClaimValue == member))
                    .ExecuteDeleteAsync(ct);
                await db.Tenants.Where(t => t.Id == tenantId && t.Slug == slug).ExecuteDeleteAsync(ct);
                await workspace.ExecuteDeleteAsync(ct);
                await transaction.CommitAsync(ct);
            }

            _notifications.Forget(tenantId);
            _logger.LogInformation("Demo workspace {TenantId} deleted.", tenantId);

            // The query filters hide the data of a closed workspace, so the tenant is matched explicitly.
            Task DeleteAsync<T>() where T : class, ITenantOwned
                => db.Set<T>().IgnoreQueryFilters().Where(e => e.TenantId == tenantId).ExecuteDeleteAsync(ct);
        }

        private CrmDbContext CreateContext(Guid tenantId = default) => new(_options, new SystemTenantProvider(tenantId));
    }
}
