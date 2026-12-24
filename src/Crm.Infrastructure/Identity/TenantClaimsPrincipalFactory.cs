namespace Crm.Infrastructure.Identity
{
    using System.Linq;
    using System.Security.Claims;
    using System.Threading.Tasks;
    using Crm.Application.Common.Multitenancy;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.Extensions.Options;

    /// <summary>
    /// A stored "tenant" claim is a membership. It must not reach the session principal, which carries only
    /// the tenant and session of the sign-in (added by the login endpoint).
    /// </summary>
    public sealed class TenantClaimsPrincipalFactory : UserClaimsPrincipalFactory<IdentityUser, IdentityRole>
    {
        public TenantClaimsPrincipalFactory(UserManager<IdentityUser> users, RoleManager<IdentityRole> roles, IOptions<IdentityOptions> options)
            : base(users, roles, options)
        {
        }

        protected override async Task<ClaimsIdentity> GenerateClaimsAsync(IdentityUser user)
        {
            var identity = await base.GenerateClaimsAsync(user);
            foreach (var claim in identity.Claims.Where(c => TenantClaims.IsTenantClaim(c.Type) || c.Type is UserSessionService.SessionClaim or TenantClaims.SandboxExpires).ToList())
            {
                identity.RemoveClaim(claim);
            }

            return identity;
        }
    }
}
