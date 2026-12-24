namespace Crm.Web.Tests.Seeding
{
    using Crm.Application.Common.Multitenancy;
    using Crm.Domain.Entities;
    using Crm.Infrastructure.Persistence;
    using Crm.Infrastructure.Seeding;
    using Microsoft.AspNetCore.Http;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;

    public class DemoDataSeederTests
    {
        private sealed class FixedTenantProvider : ITenantProvider
        {
            public FixedTenantProvider(Guid tenantId) => TenantId = tenantId;
            public Guid TenantId { get; }
        }

        private static ServiceProvider BuildServices(Guid tenantId)
        {
            var services = new ServiceCollection();
            services.AddLogging(b => b.AddConsole().SetMinimumLevel(LogLevel.Debug));
            services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();
            services.Configure<TenantOptions>(o =>
            {
                o.DefaultTenantSlug = "demo";
                o.DefaultTenantName = "Demo";
            });
            services.AddScoped<ITenantProvider>(_ => new FixedTenantProvider(tenantId));
            services.AddDbContext<CrmDbContext>(o => o.UseInMemoryDatabase($"demo-seed-{Guid.NewGuid()}"));
            return services.BuildServiceProvider();
        }

        [Fact]
        public async Task Seeding_Twice_Does_Not_Duplicate_Data()
        {
            var tenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
            using var sp = BuildServices(tenantId);

            var db = sp.GetRequiredService<CrmDbContext>();
            db.Tenants.Add(new Tenant { Id = tenantId, Name = "Demo", Slug = "demo" });
            await db.SaveChangesAsync();

            await DemoDataSeeder.SeedAsync(sp);
            await DemoDataSeeder.SeedAsync(sp);

            Assert.Equal(1, await db.Pipelines.CountAsync());
            Assert.Equal(5, await db.Stages.CountAsync());
            Assert.Equal(14, await db.Companies.CountAsync());
            Assert.Equal(25, await db.Contacts.CountAsync());
            Assert.Equal(37, await db.Deals.CountAsync());
            Assert.Equal(20, await db.Activities.CountAsync());
            Assert.Equal(16, await db.Tasks.CountAsync());
        }

        [Fact]
        public async Task Seeding_Leaves_A_Tenant_With_Records_Alone()
        {
            var tenantId = Guid.NewGuid();
            using var sp = BuildServices(tenantId);
            await using var db = sp.SystemDb(tenantId);
            db.Tenants.Add(new Tenant { Id = tenantId, Name = "Demo", Slug = "demo" });
            db.Companies.Add(new Company { TenantId = tenantId, Name = "Own company" });
            await db.SaveChangesAsync();

            await DemoDataSeeder.SeedAsync(sp);

            Assert.Equal("Own company", (await db.Companies.SingleAsync()).Name);
            Assert.Equal(0, await db.Deals.CountAsync());
        }

        [Fact]
        public async Task Seeded_Entities_Share_Same_TenantId()
        {
            var tenantId = Guid.Parse("11111111-1111-1111-1111-111111111111");
            using var sp = BuildServices(tenantId);

            var db = sp.GetRequiredService<CrmDbContext>();
            db.Tenants.Add(new Tenant { Id = tenantId, Name = "Demo", Slug = "demo" });
            await db.SaveChangesAsync();

            await DemoDataSeeder.SeedAsync(sp);

            Assert.All(await db.Pipelines.Select(p => p.TenantId).ToListAsync(), id => Assert.Equal(tenantId, id));
            Assert.All(await db.Stages.Select(s => s.TenantId).ToListAsync(), id => Assert.Equal(tenantId, id));
            Assert.All(await db.Companies.Select(c => c.TenantId).ToListAsync(), id => Assert.Equal(tenantId, id));
            Assert.All(await db.Contacts.Select(c => c.TenantId).ToListAsync(), id => Assert.Equal(tenantId, id));
            Assert.All(await db.Deals.Select(d => d.TenantId).ToListAsync(), id => Assert.Equal(tenantId, id));
        }
    }
}
