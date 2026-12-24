namespace Crm.Infrastructure.Seeding
{
    using System.Security.Claims;
    using Crm.Application.Common.Multitenancy;
    using Crm.Domain.Common;
    using Crm.Domain.Entities;
    using Crm.Infrastructure.Multitenancy;
    using Crm.Infrastructure.Persistence;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Options;

    /// <summary>The tenant, accounts and records of the public demo. Nothing else ever writes to that tenant.</summary>
    public static class PublicDemo
    {
        // Invented colleagues who own the records. Like the visitor account they have no password, so nobody can sign in as them.
        internal static readonly (string Key, string Name)[] Colleagues = [("nora", "Nora Fieldstone"), ("idris", "Idris Valemont"), ("mina", "Mina Hartwell")];

        /// <summary>
        /// Brings the demo to its known state for the given day: adds what is missing, moves the dates and
        /// removes anything that does not belong. Running it again changes nothing.
        /// </summary>
        public static async Task RefreshAsync(IServiceProvider services, DateTime todayUtc, CancellationToken ct = default)
        {
            await using var scope = services.CreateAsyncScope();
            var sp = scope.ServiceProvider;
            var slug = sp.GetRequiredService<IOptions<DemoOptions>>().Value.TenantSlug.Trim().ToLowerInvariant();
            await using var db = new CrmDbContext(sp.GetRequiredService<DbContextOptions<CrmDbContext>>(), new SystemTenantProvider(DemoTenant.Id));

            await EnsureTenantAsync(db, slug, ct);

            var users = sp.GetRequiredService<UserManager<IdentityUser>>();
            await EnsureUserAsync(users, DemoTenant.VisitorId, "visitor", "Demo visitor", "User", slug);
            var owners = new List<Guid>();
            foreach (var (key, name) in Colleagues)
            {
                var id = DemoDataSet.CreateId(DemoTenant.Id, $"user:{key}");
                await EnsureUserAsync(users, id, key, name, null, slug);
                owners.Add(id);
            }

            await ReplaceRecordsAsync(db, DemoDataSet.Create(DemoTenant.Id, todayUtc, owners), ct);
            await EndSessionsAsync(db, DateTime.UtcNow - DemoTenant.SessionLifetime, ct);
        }

        /// <summary>Deletes demo sessions that started before the given time, which also ends them.</summary>
        public static Task EndSessionsAsync(CrmDbContext db, DateTime startedBeforeUtc, CancellationToken ct = default)
            => db.UserSessions.Where(s => s.TenantId == DemoTenant.Id && s.CreatedAtUtc < startedBeforeUtc).ExecuteDeleteAsync(ct);

        private static async Task EnsureTenantAsync(CrmDbContext db, string slug, CancellationToken ct)
        {
            if (await db.Tenants.AnyAsync(t => t.Slug == slug && t.Id != DemoTenant.Id, ct))
            {
                throw new InvalidOperationException("Demo:TenantSlug belongs to another tenant. The public demo needs a tenant of its own.");
            }

            var tenant = await db.Tenants.AsTracking().FirstOrDefaultAsync(t => t.Id == DemoTenant.Id, ct);
            if (tenant is null)
            {
                db.Tenants.Add(new Tenant { Id = DemoTenant.Id, Name = "Showcase", Slug = slug });
            }
            else
            {
                tenant.Slug = slug;
            }

            await db.SaveChangesAsync(ct);
        }

        private static async Task EnsureUserAsync(UserManager<IdentityUser> users, Guid id, string key, string name, string? role, string slug)
        {
            var user = await users.FindByIdAsync(id.ToString());
            if (user is null)
            {
                user = new IdentityUser { Id = id.ToString(), UserName = $"{key}@demo.example", Email = $"{key}@demo.example" };
                Check(await users.CreateAsync(user));
            }
            else if (user.PasswordHash is not null)
            {
                throw new InvalidOperationException($"The demo account '{key}' has a password. Demo accounts must not have one.");
            }

            if (!(await users.GetClaimsAsync(user)).Any(c => c.Type == TenantClaims.TenantId))
            {
                Check(await users.AddClaimsAsync(user,
                [
                    new Claim(TenantClaims.TenantId, DemoTenant.Id.ToString()),
                    new Claim(TenantClaims.TenantSlug, slug),
                    new Claim(TenantClaims.DisplayName, name)
                ]));
            }

            if (role is not null && !await users.IsInRoleAsync(user, role))
            {
                Check(await users.AddToRoleAsync(user, role));
            }
        }

        private static async Task ReplaceRecordsAsync(CrmDbContext db, List<BaseEntity> records, CancellationToken ct)
        {
            var existing = new Dictionary<Guid, BaseEntity>();
            foreach (var set in new IQueryable<BaseEntity>[] { db.Pipelines, db.Stages, db.Companies, db.Contacts, db.Deals, db.Activities, db.Tasks, db.Attachments })
            {
                foreach (var record in await set.AsTracking().ToListAsync(ct))
                {
                    existing.Add(record.Id, record);
                }
            }

            foreach (var record in records)
            {
                if (!existing.Remove(record.Id, out var current))
                {
                    db.Add(record);
                    continue;
                }

                record.ConcurrencyStamp = current.ConcurrencyStamp;
                if (record is IHasCreatedAt added)
                {
                    added.CreatedAtUtc = ((IHasCreatedAt)current).CreatedAtUtc;
                }

                db.Entry(current).CurrentValues.SetValues(record);
            }

            db.RemoveRange(existing.Values);
            await db.SaveChangesAsync(ct);

            // The daily move of the dates is not a history worth keeping.
            await db.AuditEntries.Where(a => a.TenantId == DemoTenant.Id).ExecuteDeleteAsync(ct);
        }

        private static void Check(IdentityResult result)
        {
            if (!result.Succeeded)
            {
                throw new InvalidOperationException($"The demo accounts could not be created: {string.Join(", ", result.Errors.Select(e => e.Description))}");
            }
        }
    }
}
