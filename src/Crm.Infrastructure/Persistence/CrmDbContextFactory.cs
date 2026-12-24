namespace Crm.Infrastructure.Persistence
{
    using Crm.Application.Common.Multitenancy;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Design;

    internal sealed class NullTenantProvider : ITenantProvider
    {
        public Guid TenantId => Guid.Empty;
    }

    public class CrmDbContextFactory : IDesignTimeDbContextFactory<CrmDbContext>
    {
        public CrmDbContext CreateDbContext(string[] args)
        {
            var optionsBuilder = new DbContextOptionsBuilder<CrmDbContext>();
            var connectionString = Environment.GetEnvironmentVariable("CRM_DB_CONNECTION")
                // Enough for "migrations add", which never connects. "database update" needs the variable.
                ?? "Host=localhost;Database=blazor_crm";

            optionsBuilder.UseNpgsql(connectionString);
            return new CrmDbContext(optionsBuilder.Options, new NullTenantProvider());
        }
    }
}
