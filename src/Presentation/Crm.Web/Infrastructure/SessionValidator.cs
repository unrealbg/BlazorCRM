namespace Crm.Web.Infrastructure
{
    using System.Security.Claims;
    using Crm.Application.Common.Multitenancy;
    using Microsoft.AspNetCore.Authentication;
    using Microsoft.AspNetCore.Authentication.Cookies;
    using Microsoft.AspNetCore.Components.Authorization;
    using Microsoft.AspNetCore.Components.Server;
    using Microsoft.AspNetCore.Identity;

    /// <summary>
    /// Re-checks a signed-in session against the database, so that a password change, a lockout, a lost
    /// role or a removed tenant membership ends or updates existing sessions.
    /// </summary>
    public sealed class SessionValidator
    {
        private readonly SignInManager<IdentityUser> _signIn;
        private readonly IUserTenantMembership _membership;

        public SessionValidator(SignInManager<IdentityUser> signIn, IUserTenantMembership membership)
        {
            _signIn = signIn;
            _membership = membership;
        }

        public static TimeSpan GetInterval(IConfiguration configuration)
            => TimeSpan.FromSeconds(configuration.GetValue<int?>("Session:RevalidationSeconds") ?? 300);

        /// <summary>Returns the refreshed principal for the same tenant, or null when the session is no longer valid.</summary>
        public async Task<ClaimsPrincipal?> ValidateAsync(ClaimsPrincipal? principal, CancellationToken ct = default)
        {
            var tenantId = principal.GetActiveTenantId();
            if (tenantId is null
                || await _signIn.ValidateSecurityStampAsync(principal) is not { } user
                || await _signIn.UserManager.IsLockedOutAsync(user)
                || !await _membership.IsMemberAsync(user.Id, tenantId.Value, ct))
            {
                return null;
            }

            var refreshed = await _signIn.CreateUserPrincipalAsync(user);
            ((ClaimsIdentity)refreshed.Identity!).AddClaims(
                principal!.Claims.Where(c => TenantClaims.IsTenantClaim(c.Type)).Select(c => new Claim(c.Type, c.Value)));
            return refreshed;
        }
    }

    public static class CookieSessionValidation
    {
        public static async Task ValidateAsync(CookieValidatePrincipalContext context)
        {
            var services = context.HttpContext.RequestServices;
            var interval = SessionValidator.GetInterval(services.GetRequiredService<IConfiguration>());
            if (context.Properties.IssuedUtc is { } issued && DateTimeOffset.UtcNow - issued < interval)
            {
                return;
            }

            var refreshed = await services.GetRequiredService<SessionValidator>().ValidateAsync(context.Principal, context.HttpContext.RequestAborted);
            if (refreshed is null)
            {
                context.RejectPrincipal();
                await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
                return;
            }

            context.ReplacePrincipal(refreshed);
            context.ShouldRenew = true;
        }
    }

    /// <summary>Applies the same check to open Blazor circuits, which outlive the request that authenticated them.</summary>
    public sealed class RevalidatingSessionStateProvider : RevalidatingServerAuthenticationStateProvider
    {
        // Zero means "on every request" for cookies; a circuit has no requests and would loop without a pause.
        private static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(5);

        private readonly IServiceScopeFactory _scopes;

        public RevalidatingSessionStateProvider(ILoggerFactory loggerFactory, IServiceScopeFactory scopes, IConfiguration configuration)
            : base(loggerFactory)
        {
            _scopes = scopes;
            var interval = SessionValidator.GetInterval(configuration);
            RevalidationInterval = interval < MinimumInterval ? MinimumInterval : interval;
        }

        protected override TimeSpan RevalidationInterval { get; }

        protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
        {
            await using var scope = _scopes.CreateAsyncScope();
            var refreshed = await scope.ServiceProvider.GetRequiredService<SessionValidator>().ValidateAsync(authenticationState.User, cancellationToken);
            return refreshed is not null && Roles(refreshed).SetEquals(Roles(authenticationState.User));
        }

        private static HashSet<string> Roles(ClaimsPrincipal user) => user.FindAll(ClaimTypes.Role).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
    }
}
