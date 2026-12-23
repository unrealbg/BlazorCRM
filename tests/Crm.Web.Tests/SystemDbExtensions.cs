namespace Crm.Web.Tests
{
    using Crm.Infrastructure.Multitenancy;
    using Crm.Infrastructure.Persistence;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;

    internal static class SystemDbExtensions
    {
        /// <summary>A context for test data. The registered one refuses tenant writes without a signed-in user.</summary>
        public static CrmDbContext SystemDb(this IServiceProvider services, Guid tenantId = default)
            => new(services.GetRequiredService<DbContextOptions<CrmDbContext>>(), new SystemTenantProvider(tenantId));
    }
}
