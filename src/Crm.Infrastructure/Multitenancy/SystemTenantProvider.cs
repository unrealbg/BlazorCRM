namespace Crm.Infrastructure.Multitenancy
{
    using Crm.Application.Common.Multitenancy;

    /// <summary>
    /// Marks a DbContext that works for the application itself, such as seeding at startup. It is the only
    /// way to write tenant data without a signed-in user, so it must never be registered for injection.
    /// </summary>
    public sealed class SystemTenantProvider : ITenantProvider
    {
        public SystemTenantProvider(Guid tenantId = default) => TenantId = tenantId;

        public Guid TenantId { get; }
    }
}
