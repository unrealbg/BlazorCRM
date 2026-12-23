namespace Crm.Infrastructure.Identity
{
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Crm.Application.Common.Multitenancy;
    using Crm.Infrastructure.Persistence;
    using Microsoft.EntityFrameworkCore;

    public sealed class TenantUserDirectory : ITenantUserDirectory
    {
        private readonly IDbContextFactory<CrmDbContext> _contexts;
        private readonly ITenantProvider _tenant;

        public TenantUserDirectory(IDbContextFactory<CrmDbContext> contexts, ITenantProvider tenant)
        {
            _contexts = contexts;
            _tenant = tenant;
        }

        public async Task<IReadOnlyList<TenantUser>> GetUsersAsync(CancellationToken ct = default)
        {
            var tenantId = _tenant.TenantId.ToString();

            await using var db = _contexts.CreateDbContext();
            var users = await db.Users.AsNoTracking()
                .Where(u => db.UserClaims.Any(c => c.UserId == u.Id && c.ClaimType == TenantClaims.TenantId && c.ClaimValue == tenantId))
                .OrderBy(u => u.Email)
                .Select(u => new { u.Id, u.Email, u.UserName })
                .ToListAsync(ct);

            return users
                .Select(u => new TenantUser(u.Id, string.IsNullOrWhiteSpace(u.Email) ? (u.UserName ?? u.Id) : u.Email))
                .ToList();
        }
    }
}
