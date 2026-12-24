namespace Crm.Infrastructure.Identity
{
    using Crm.Application.Common.Multitenancy;
    using Crm.Domain.Entities;
    using Crm.Infrastructure.Multitenancy;
    using Crm.Infrastructure.Persistence;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Hosting;
    using Microsoft.Extensions.Logging;
    using Microsoft.Extensions.Options;

    public static class IdentitySeeder
    {
        /// <summary>The admin password that used to be published in this repository's README.</summary>
        public const string PublishedAdminPassword = "Admin123$";

        private sealed class IdentitySeederLog { }
        public static async Task SeedAsync(IServiceProvider services, IConfiguration configuration)
        {
            using var scope = services.CreateScope();
            var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var logger = scope.ServiceProvider.GetRequiredService<ILogger<IdentitySeederLog>>();
            var environment = scope.ServiceProvider.GetRequiredService<IHostEnvironment>();
            var options = scope.ServiceProvider.GetRequiredService<IOptions<TenantOptions>>().Value;
            var dbOptions = scope.ServiceProvider.GetRequiredService<DbContextOptions<CrmDbContext>>();

            var tenantSlug = string.IsNullOrWhiteSpace(options.DefaultTenantSlug) ? "demo" : options.DefaultTenantSlug;
            var tenantName = string.IsNullOrWhiteSpace(options.DefaultTenantName) ? "Demo" : options.DefaultTenantName;

            await using var seedDb = new CrmDbContext(dbOptions, new SystemTenantProvider(Guid.Empty));
            var tenant = await seedDb.Tenants.AsNoTracking().FirstOrDefaultAsync(t => t.Slug == tenantSlug);
            if (tenant is null)
            {
                tenant = new Tenant
                {
                    Id = Guid.NewGuid(),
                    Name = tenantName,
                    Slug = tenantSlug
                };
                await seedDb.Tenants.AddAsync(tenant);
                await seedDb.SaveChangesAsync();
                logger.LogInformation("Seeded tenant {TenantId} ({TenantName}) for identity.", tenant.Id, tenantName);
            }
            else
            {
                logger.LogInformation("Tenant {TenantId} already exists. Skipping tenant seed for identity.", tenant.Id);
            }

            if (tenant.Id == DemoTenant.Id)
            {
                throw new InvalidOperationException("Tenancy:DefaultTenantSlug is the public demo. The administrator needs a private tenant.");
            }

            var accessor = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();
            accessor.Current = new TenantContext(tenant.Id, tenant.Slug, tenant.Name);

            var rolesCfg = configuration.GetSection("Seed:Roles").GetChildren().Select(c => c.Value!).Where(v => !string.IsNullOrWhiteSpace(v));
            var roles = rolesCfg
                .Concat(new[] { "Admin", "Manager", "User" })
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

            foreach (var role in roles)
            {
                if (!await roleManager.RoleExistsAsync(role))
                {
                    await roleManager.CreateAsync(new IdentityRole(role));
                    logger.LogInformation("Created role '{Role}'.", role);
                }
                else
                {
                    logger.LogInformation("Role '{Role}' already exists.", role);
                }
            }

            var adminEmail = configuration["Seed:AdminEmail"] ?? "admin@local";
            var adminPassword = configuration["Seed:AdminPassword"];
            var adminRolesCfg = configuration.GetSection("Seed:AdminRoles").Get<string[]>() ?? new[] { "Admin" };

            var admin = await userManager.FindByEmailAsync(adminEmail);
            if (admin is null)
            {
                if (string.IsNullOrWhiteSpace(adminPassword))
                {
                    if (environment.IsDevelopment())
                    {
                        logger.LogWarning("No admin user was created. Set Seed:AdminPassword (for example with 'dotnet user-secrets') and restart.");
                        return;
                    }

                    throw new InvalidOperationException("Seed:AdminPassword is required to create the first admin user.");
                }

                admin = new IdentityUser
                {
                    UserName = adminEmail,
                    Email = adminEmail,
                    EmailConfirmed = true
                };
                var result = await userManager.CreateAsync(admin, adminPassword);
                if (!result.Succeeded)
                {
                    var error = string.Join(", ", result.Errors.Select(e => e.Description));
                    throw new InvalidOperationException($"Failed to create admin user: {error}");
                }

                logger.LogInformation("Created admin user '{AdminEmail}'.", adminEmail);
            }
            else
            {
                if (!environment.IsDevelopment() && await userManager.CheckPasswordAsync(admin, PublishedAdminPassword))
                {
                    throw new InvalidOperationException("The existing admin user still has the publicly known default password. Change it before starting.");
                }

                logger.LogInformation("Admin user '{AdminEmail}' already exists.", adminEmail);
            }

            // Before the roles: a refused account must not keep them.
            var claims = await userManager.GetClaimsAsync(admin);
            if (claims.Any(c => c.Type == "tenant" && c.Value != tenant.Id.ToString()))
            {
                throw new InvalidOperationException("Seed:AdminEmail belongs to another tenant. Use a separate account for each tenant.");
            }

            foreach (var role in adminRolesCfg)
            {
                if (!await userManager.IsInRoleAsync(admin, role))
                {
                    await userManager.AddToRoleAsync(admin, role);
                    logger.LogInformation("Added role '{Role}' to admin user.", role);
                }
                else
                {
                    logger.LogInformation("Admin user already has role '{Role}'.", role);
                }
            }

            if (!claims.Any(c => c.Type == "tenant"))
            {
                await userManager.AddClaimAsync(admin, new System.Security.Claims.Claim("tenant", tenant.Id.ToString()));
            }

            if (!claims.Any(c => c.Type == "tenant_slug" && c.Value == tenant.Slug))
            {
                await userManager.AddClaimAsync(admin, new System.Security.Claims.Claim("tenant_slug", tenant.Slug));
            }
        }
    }
}
