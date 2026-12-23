namespace Crm.Infrastructure.Sandbox
{
    /// <summary>
    /// Marks a tenant as a temporary demo workspace. Only tenants with such a row can be changed by demo
    /// visitors, and only they are ever deleted. The row is written first and removed last.
    /// </summary>
    public sealed class SandboxWorkspace
    {
        public const string SlugPrefix = "sandbox-";

        /// <summary>The accounts of a workspace have addresses in this domain, which is reserved and receives no mail.</summary>
        public const string EmailDomain = "@sandbox.example";

        public Guid TenantId { get; set; }

        /// <summary>The visitor. Nobody else can use the workspace.</summary>
        public string UserId { get; set; } = default!;

        public DateTime CreatedAtUtc { get; set; }

        public DateTime ExpiresAtUtc { get; set; }

        /// <summary>Set when the visitor leaves or cleanup starts. The workspace is closed from then on.</summary>
        public DateTime? EndedAtUtc { get; set; }

        /// <summary>Keyed hash of the client address, to limit how many workspaces one address holds.</summary>
        public string ClientKey { get; set; } = default!;

        public int ChangeCount { get; set; }

        public static string SlugFor(Guid tenantId) => $"{SlugPrefix}{tenantId:N}";

        public bool IsOpenTo(string userId, DateTime nowUtc)
            => EndedAtUtc is null && ExpiresAtUtc > nowUtc && string.Equals(UserId, userId, StringComparison.Ordinal);
    }
}
