namespace Crm.Infrastructure.Persistence
{
    using Crm.Application.Common.Abstractions;
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Security;
    using Microsoft.EntityFrameworkCore;

    /// <summary>
    /// Creates a context per operation for the tenant and user of the current scope. A Blazor circuit is one
    /// long scope whose components load data at the same time, and a DbContext allows neither parallel use
    /// nor recovery from a rejected change.
    /// </summary>
    public sealed class TenantDbContextFactory : IDbContextFactory<CrmDbContext>
    {
        private readonly DbContextOptions<CrmDbContext> _options;
        private readonly ITenantProvider _tenant;
        private readonly ICurrentUser? _user;
        private readonly IMutationAuthorizer? _authorizer;

        public TenantDbContextFactory(DbContextOptions<CrmDbContext> options, ITenantProvider tenant, ICurrentUser? user = null, IMutationAuthorizer? authorizer = null)
        {
            _options = options;
            _tenant = tenant;
            _user = user;
            _authorizer = authorizer;
        }

        public CrmDbContext CreateDbContext() => new(_options, _tenant, _user, _authorizer);
    }
}
