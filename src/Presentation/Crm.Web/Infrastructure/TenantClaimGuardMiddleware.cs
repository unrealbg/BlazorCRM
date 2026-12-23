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
                if (claimed is Guid workspace && ctx.IsPublicDemo() && ctx.User.HasClaim(c => c.Type == TenantClaims.SandboxExpires))
                {
                    // The one exception: on the demo host a visitor works in a workspace of their own. The session check of
                    // this request found it in the database, open and owned by this user; nothing in the request selects it.
                    accessor.Current = new TenantContext(
                        workspace,
                        ctx.User.FindFirstValue(TenantClaims.TenantSlug) ?? string.Empty,
                        ctx.User.FindFirstValue(TenantClaims.TenantName) ?? string.Empty);
                }
                else if (claimed is null || claimed != accessor.Current?.TenantId)
                {
                    logger.LogWarning("Rejected credentials of tenant {ClaimedTenantId} on tenant {TenantId}.", claimed, accessor.Current?.TenantId);
                    ctx.User = new ClaimsPrincipal(new ClaimsIdentity());
                }
            }

            return _next(ctx);
        }
    }
}
