namespace Crm.Infrastructure.Multitenancy
{
    using Crm.Application.Common.Multitenancy;
    using System;

    /// <summary>
    /// The tenant of the current scope. It is set by TenantResolutionMiddleware for requests, by
    /// TenantCircuitHandler for Blazor circuits, and explicitly by background jobs. HttpContext is
    /// deliberately not consulted: inside a circuit it can be stale.
    /// </summary>
    public sealed class ScopedTenantProvider : ITenantProvider
    {
        private readonly ITenantContextAccessor _accessor;

        public ScopedTenantProvider(ITenantContextAccessor accessor) => _accessor = accessor;

        public Guid TenantId => CurrentTenantId ?? throw new InvalidOperationException("Tenant context is not available.");

        public Guid? CurrentTenantId => _accessor.Current?.TenantId;
    }
}
