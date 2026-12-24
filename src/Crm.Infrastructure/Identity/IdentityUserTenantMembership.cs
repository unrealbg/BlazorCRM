namespace Crm.Infrastructure.Identity
{
    using System;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Crm.Application.Common.Multitenancy;
    using Crm.Infrastructure.Persistence;
    using Microsoft.EntityFrameworkCore;

    public sealed class IdentityUserTenantMembership : IUserTenantMembership
    {
        private readonly CrmDbContext _db;

        public IdentityUserTenantMembership(CrmDbContext db)
        {
            _db = db;
        }

        public async Task<bool> IsMemberAsync(string userId, Guid tenantId, CancellationToken ct = default)
            => await GetMembershipIdAsync(userId, tenantId, ct) is not null;

        public async Task<string?> GetMembershipIdAsync(string userId, Guid tenantId, CancellationToken ct = default)
        {
            // An account belongs to one tenant. Roles are not stored per tenant, so an account with several
            // memberships would carry its role from one tenant into another; it is refused everywhere.
            var claims = await _db.UserClaims.AsNoTracking()
                .Where(c => c.UserId == userId && c.ClaimType == TenantClaims.TenantId)
                .OrderBy(c => c.Id)
                .Select(c => new { c.Id, c.ClaimValue })
                .ToListAsync(ct);
            return claims.Count > 0 && claims.All(c => Guid.TryParse(c.ClaimValue, out var id) && id == tenantId)
                ? string.Join(',', claims.Select(c => c.Id))
                : null;
        }
    }
}
