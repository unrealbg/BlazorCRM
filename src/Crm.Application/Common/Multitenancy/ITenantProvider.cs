namespace Crm.Application.Common.Multitenancy
{
    public interface ITenantProvider
    {
        /// <summary>The active tenant. Throws when there is none, so tenant-scoped queries fail closed.</summary>
        Guid TenantId { get; }

        /// <summary>The active tenant, or null for work that runs outside any tenant (startup, seeding).</summary>
        Guid? CurrentTenantId => TenantId;
    }
}
