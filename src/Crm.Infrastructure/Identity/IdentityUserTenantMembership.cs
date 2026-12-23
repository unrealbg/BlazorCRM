namespace Crm.Infrastructure.Identity
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;
    using Crm.Application.Common.Multitenancy;
    using Microsoft.AspNetCore.Identity;

    public sealed class IdentityUserTenantMembership : IUserTenantMembership
    {
        private readonly UserManager<IdentityUser> _users;

        public IdentityUserTenantMembership(UserManager<IdentityUser> users)
        {
            _users = users;
        }

        public async Task<bool> IsMemberAsync(string userId, Guid tenantId, CancellationToken ct = default)
        {
            var user = await _users.FindByIdAsync(userId);
            if (user is null)
            {
                return false;
            }

            // An account belongs to one tenant. Roles are not stored per tenant, so an account with several
            // memberships would carry its role from one tenant into another; it is refused everywhere.
            var tenants = (await _users.GetClaimsAsync(user))
                .Where(c => c.Type == TenantClaims.TenantId)
                .Select(c => c.Value)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();
            return tenants.Length == 1 && Guid.TryParse(tenants[0], out var only) && only == tenantId;
        }
    }
}
