namespace Crm.Infrastructure.Seeding
{
    using Crm.Application.Common.Multitenancy;
    using Crm.Domain.Entities;
    using Crm.Infrastructure.Multitenancy;
    using Crm.Infrastructure.Persistence;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;

    /// <summary>
    /// Adds the sample records to the default (private) tenant, to try the application with. It only fills an
    /// empty tenant: records that exist, or that someone has deleted, are left alone.
    /// </summary>
    public static class DemoDataSeeder
    {
        private sealed class DemoDataSeederLog { }

        public static async Task SeedAsync(IServiceProvider sp, CancellationToken ct = default)
        {
            var logger = sp.GetRequiredService<ILogger<DemoDataSeederLog>>();
            var options = sp.GetRequiredService<IOptions<TenantOptions>>().Value;
            var dbOptions = sp.GetRequiredService<DbContextOptions<CrmDbContext>>();
            var slug = string.IsNullOrWhiteSpace(options.DefaultTenantSlug) ? "demo" : options.DefaultTenantSlug;
            var name = string.IsNullOrWhiteSpace(options.DefaultTenantName) ? "Demo" : options.DefaultTenantName;

            await using var system = new CrmDbContext(dbOptions, new SystemTenantProvider(Guid.Empty));
            var tenant = await system.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Slug == slug, ct);
            if (tenant is null)
            {
                tenant = new Tenant { Id = Guid.NewGuid(), Name = name, Slug = slug };
                system.Tenants.Add(tenant);
                await system.SaveChangesAsync(ct);
            }

            await using var db = new CrmDbContext(dbOptions, new SystemTenantProvider(tenant.Id));
            if (await db.Pipelines.AnyAsync(ct) || await db.Companies.AnyAsync(ct) || await db.Contacts.AnyAsync(ct))
            {
                logger.LogInformation("Tenant {TenantId} already has data. Skipping the sample records.", tenant.Id);
                return;
            }

            var tenantId = tenant.Id.ToString();
            var owners = await db.UserClaims.AsNoTracking()
                .Where(c => c.ClaimType == TenantClaims.TenantId && c.ClaimValue == tenantId)
                .OrderBy(c => c.Id)
                .Select(c => c.UserId)
                .ToListAsync(ct);
            db.AddRange(DemoDataSet.Create(tenant.Id, DateTime.UtcNow, owners.Select(Guid.Parse).ToList()));
            await db.SaveChangesAsync(ct);
            logger.LogInformation("Added the sample records to tenant {TenantId}.", tenant.Id);
        }
    }
}
