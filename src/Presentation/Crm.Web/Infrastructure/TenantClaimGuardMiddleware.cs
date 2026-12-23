namespace Crm.Web.Infrastructure
{
    using System.Security.Claims;
    using Crm.Application.Common.Multitenancy;

    /// <summary>
    /// A session or token is valid only for the tenant it was issued for. When the signed-in tenant is not
    /// the tenant of the host, the request continues as anonymous: every tenant uses the same signing keys,
    /// so the signature alone does not prove access to this tenant.
    /// </summary>
    public sealed class TenantClaimGuardMiddleware
    {
        private readonly RequestDelegate _next;

        public TenantClaimGuardMiddleware(RequestDelegate next) => _next = next;

        public Task InvokeAsync(HttpContext ctx, ITenantContextAccessor accessor, ILogger<TenantClaimGuardMiddleware> logger)
        {
            if (ctx.User.Identity?.IsAuthenticated == true)
            {
                var claimed = ctx.User.GetActiveTenantId();
                if (claimed is null || claimed != accessor.Current?.TenantId)
                {
                    logger.LogWarning("Rejected credentials of tenant {ClaimedTenantId} on tenant {TenantId}.", claimed, accessor.Current?.TenantId);
                    ctx.User = new ClaimsPrincipal(new ClaimsIdentity());
                }
            }

            return _next(ctx);
        }
    }
}
