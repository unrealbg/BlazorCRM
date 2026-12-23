namespace Crm.Infrastructure.Security
{
    using Crm.Application.Common.Abstractions;
    using Crm.Application.Common.Behaviors;
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Security;
    using Crm.Infrastructure.Identity;
    using Microsoft.Extensions.DependencyInjection;

    public sealed class MutationAuthorizer : IMutationAuthorizer
    {
        private readonly IServiceScopeFactory _scopes;
        private readonly ICurrentPrincipal _principal;
        private readonly ITenantProvider _tenant;
        private readonly IPermissionEvaluator _evaluator;

        public MutationAuthorizer(IServiceScopeFactory scopes, ICurrentPrincipal principal, ITenantProvider tenant, IPermissionEvaluator evaluator)
        {
            _scopes = scopes;
            _principal = principal;
            _tenant = tenant;
            _evaluator = evaluator;
        }

        public async Task EnsureAsync(IReadOnlyCollection<string> permissions, CancellationToken ct = default)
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

            foreach (var permission in permissions)
            {
                if (string.IsNullOrWhiteSpace(permission) || !_evaluator.HasPermission(current, permission))
                {
                    throw new PermissionDeniedException(permission, isAuthenticated: true);
                }
            }
        }
    }
}
