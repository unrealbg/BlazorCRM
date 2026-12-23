namespace Crm.Application.Common.Multitenancy
{
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    public sealed record TenantUser(string Id, string DisplayName);

    /// <summary>Lists the users that belong to the active tenant.</summary>
    public interface ITenantUserDirectory
    {
        Task<IReadOnlyList<TenantUser>> GetUsersAsync(CancellationToken ct = default);
    }
}
