namespace Crm.Web.Infrastructure
{
    using System.Security.Claims;
    using Crm.Infrastructure.Identity;
    using Microsoft.AspNetCore.Authentication;
    using Microsoft.AspNetCore.Authentication.Cookies;
    using Microsoft.AspNetCore.Authentication.JwtBearer;
    using Microsoft.AspNetCore.Components.Authorization;
    using Microsoft.AspNetCore.Components.Server;
    using Microsoft.AspNetCore.Identity;

    /// <summary>
    /// Checks the session behind a cookie or access token on every request, and continues with the roles
    /// that the user has now instead of those at sign-in.
    /// </summary>
    public static class RequestSessionValidation
    {
        public static async Task ValidateCookieAsync(CookieValidatePrincipalContext context)
        {
            if (await ValidateAsync(context.HttpContext, context.Principal) is { } current)
            {
                context.ReplacePrincipal(current);
                return;
            }

            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(IdentityConstants.ApplicationScheme);
        }

        public static async Task ValidateTokenAsync(TokenValidatedContext context)
        {
            if (await ValidateAsync(context.HttpContext, context.Principal) is { } current)
            {
                context.Principal = current;
                return;
            }

            context.Fail("The session has ended.");
        }

        private static Task<ClaimsPrincipal?> ValidateAsync(HttpContext ctx, ClaimsPrincipal? principal)
            => ctx.RequestServices.GetRequiredService<UserSessionService>().ValidateAsync(principal, ctx.RequestAborted);
    }

    /// <summary>Applies the same check to open Blazor circuits, which outlive the request that authenticated them.</summary>
    public sealed class RevalidatingSessionStateProvider : RevalidatingServerAuthenticationStateProvider
    {
        private readonly IServiceScopeFactory _scopes;

        public RevalidatingSessionStateProvider(ILoggerFactory loggerFactory, IServiceScopeFactory scopes, IConfiguration configuration)
            : base(loggerFactory)
        {
            _scopes = scopes;
            RevalidationInterval = UserSessionService.GetRevalidationInterval(configuration);
        }

        protected override TimeSpan RevalidationInterval { get; }

        protected override async Task<bool> ValidateAuthenticationStateAsync(AuthenticationState authenticationState, CancellationToken cancellationToken)
        {
            await using var scope = _scopes.CreateAsyncScope();
            var current = await scope.ServiceProvider.GetRequiredService<UserSessionService>().ValidateAsync(authenticationState.User, cancellationToken);
            return current is not null && Roles(current).SetEquals(Roles(authenticationState.User));
        }

        private static HashSet<string> Roles(ClaimsPrincipal user) => user.FindAll(ClaimTypes.Role).Select(c => c.Value).ToHashSet(StringComparer.Ordinal);
    }
}
