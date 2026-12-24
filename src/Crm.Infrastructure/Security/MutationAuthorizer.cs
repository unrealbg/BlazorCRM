namespace Crm.Infrastructure.Security
{
    using System.Security.Claims;
    using Crm.Application.Common.Abstractions;
    using Crm.Application.Common.Behaviors;
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Security;
    using Crm.Infrastructure.Identity;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Options;

    public sealed class MutationAuthorizer : IMutationAuthorizer
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ICurrentPrincipal _principal;
        private readonly ITenantProvider _tenant;
        private readonly IPermissionEvaluator _evaluator;
        private readonly DemoOptions _demo;

        public MutationAuthorizer(IServiceScopeFactory scopes, ICurrentPrincipal principal, ITenantProvider tenant, IPermissionEvaluator evaluator, IOptions<DemoOptions> demo)
        {
            _scopes = scopes;
            _principal = principal;
            _tenant = tenant;
            _evaluator = evaluator;
            _demo = demo.Value;
        }

        public async Task<SandboxGrant?> EnsureAsync(IReadOnlyCollection<string> permissions, CancellationToken ct = default)
        {
            var user = _principal.User;
            var requested = string.Join(", ", permissions);
            if (user.GetActiveTenantId() is not Guid tenantId || tenantId != _tenant.CurrentTenantId)
            {
                throw new PermissionDeniedException(requested, isAuthenticated: false);
            }

            // A scope of its own: the caller's context may be in the middle of saving, and may have the user cached.
            await using var scope = _scopes.CreateAsyncScope();
            var current = await scope.ServiceProvider.GetRequiredService<UserSessionService>().ValidateAsync(user, ct)
                ?? throw new PermissionDeniedException(requested, isAuthenticated: false);

            if (tenantId == DemoTenant.Id)
            {
                // Whatever roles an account gets there by mistake, the public demo stays as it was seeded.
                throw new PermissionDeniedException(requested, isAuthenticated: true);
            }

            // The claim was read from the database a moment ago; the caller's own claims are not used here.
            var isWorkspace = current.HasClaim(c => c.Type == TenantClaims.SandboxExpires);
            if (_demo.OffersSandbox && !isWorkspace)
            {
                // An instance that hands out workspaces to strangers has nothing else that may be changed.
                throw new PermissionDeniedException(requested, isAuthenticated: true);
            }

            foreach (var permission in permissions)
            {
                if (string.IsNullOrWhiteSpace(permission) || !_evaluator.HasPermission(current, permission))
                {
                    throw new PermissionDeniedException(permission, isAuthenticated: true);
                }
            }

            return isWorkspace ? new SandboxGrant(tenantId, current.FindFirstValue(ClaimTypes.NameIdentifier)!, _demo.Sandbox) : null;
        }
    }
}
