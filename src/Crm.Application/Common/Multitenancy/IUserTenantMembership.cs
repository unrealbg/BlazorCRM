namespace Crm.Application.Common.Multitenancy
{
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    public interface IUserTenantMembership
    {
        Task<bool> IsMemberAsync(string userId, Guid tenantId, CancellationToken ct = default);

        /// <summary>
        /// Identifies the user's current membership of the tenant, or null when there is none. A membership
        /// that was removed and granted again has another identifier.
        /// </summary>
        Task<string?> GetMembershipIdAsync(string userId, Guid tenantId, CancellationToken ct = default);
    }
}
