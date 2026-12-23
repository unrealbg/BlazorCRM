namespace Crm.Infrastructure.Identity
{
    using System.Linq;
    using System.Security.Claims;
    using System.Threading.Tasks;
    using Crm.Application.Common.Multitenancy;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.Extensions.Options;

    /// <summary>
    /// Stored "tenant" claims are memberships and a user may have several. They must not reach the session
    /// principal, which carries only the tenant the user signed in to (added by the login endpoint).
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
            foreach (var claim in identity.Claims.Where(c => TenantClaims.IsTenantClaim(c.Type)).ToList())
            {
                identity.RemoveClaim(claim);
            }

            return identity;
        }
    }
}
