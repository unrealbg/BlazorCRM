namespace Crm.Infrastructure.Identity
{
    /// <summary>One sign-in on one device. Cookies, access tokens and refresh tokens are valid only while it is.</summary>
    public sealed class UserSession
    {
        public Guid Id { get; set; }

        public string UserId { get; set; } = default!;

        public Guid TenantId { get; set; }

        /// <summary>
        /// Hash of the user's security stamp and tenant membership at sign-in. A password change alters the
        /// stamp, and a membership that is granted again is a new one, so neither revives the session.
        /// </summary>
        public string SecurityStampHash { get; set; } = default!;

        public DateTime CreatedAtUtc { get; set; }

        public DateTime? RevokedAtUtc { get; set; }
    }
}
