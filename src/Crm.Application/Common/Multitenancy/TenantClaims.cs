namespace Crm.Application.Common.Multitenancy
{
    using System;
    using System.Linq;
    using System.Security.Claims;

    public static class TenantClaims
    {
        public const string TenantId = "tenant";
        public const string TenantSlug = "tenant_slug";
        public const string TenantName = "tenant_name";

        /// <summary>Optional name of a user, shown instead of the email address.</summary>
        public const string DisplayName = "display_name";

        /// <summary>
        /// End of a temporary demo workspace. Only the session check adds it, from the database and on every
        /// request; it is never taken over from a cookie, a token or a stored claim.
        /// </summary>
        public const string SandboxExpires = "sandbox_expires";

        public static bool IsTenantClaim(string type) => type is TenantId or TenantSlug or TenantName;

        /// <summary>
        /// Returns the single tenant the principal is signed in to. A principal that carries no tenant,
        /// or more than one, has no active tenant.
        /// </summary>
        public static Guid? GetActiveTenantId(this ClaimsPrincipal? principal)
        {
            if (principal?.Identity?.IsAuthenticated != true)
            {
                return null;
            }

            var values = principal.FindAll(TenantId).Select(c => c.Value).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            return values.Length == 1 && Guid.TryParse(values[0], out var id) && id != Guid.Empty ? id : null;
        }
    }
}
