namespace Crm.Infrastructure.Identity
{
    using System.Globalization;
    using System.Security.Claims;
    using Crm.Application.Common.Multitenancy;
    using Crm.Infrastructure.Persistence;
    using Crm.Infrastructure.Security;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.Options;

    /// <summary>Starts, checks and ends sign-in sessions. Every check reads the database.</summary>
    public sealed class UserSessionService
    {
        public const string SessionClaim = "session_id";

        private const int DefaultRevalidationSeconds = 30;
        private const int MinimumRevalidationSeconds = 5;

        private readonly CrmDbContext _db;
        private readonly UserManager<IdentityUser> _users;
        private readonly IUserClaimsPrincipalFactory<IdentityUser> _principals;
        private readonly IUserTenantMembership _membership;
        private readonly DemoOptions _demo;

        public UserSessionService(
            CrmDbContext db,
            UserManager<IdentityUser> users,
            IUserClaimsPrincipalFactory<IdentityUser> principals,
            IUserTenantMembership membership,
            IOptions<DemoOptions> demo)
        {
            _db = db;
            _users = users;
            _principals = principals;
            _membership = membership;
            _demo = demo.Value;
        }

        /// <summary>
        /// How long an open circuit or hub connection may keep reading before it is checked again.
        /// HTTP requests and changes to data do not wait for this: they are checked every time.
        /// </summary>
        public static TimeSpan GetRevalidationInterval(IConfiguration configuration)
            => TimeSpan.FromSeconds(Math.Max(MinimumRevalidationSeconds, configuration.GetValue<int?>("Session:RevalidationSeconds") ?? DefaultRevalidationSeconds));

        public static Guid? GetSessionId(ClaimsPrincipal? principal)
            => Guid.TryParse(principal?.FindFirstValue(SessionClaim), out var id) ? id : null;

        public async Task<Guid> StartAsync(IdentityUser user, Guid tenantId, CancellationToken ct = default)
        {
            var membershipId = await _membership.GetMembershipIdAsync(user.Id, tenantId, ct)
                ?? throw new InvalidOperationException("Only a member of the tenant can sign in to it.");
            var session = new UserSession
            {
                Id = Guid.NewGuid(),
                UserId = user.Id,
                TenantId = tenantId,
                SecurityStampHash = Hash(user, membershipId),
                CreatedAtUtc = DateTime.UtcNow
            };
            _db.UserSessions.Add(session);
            await _db.SaveChangesAsync(ct);
            return session.Id;
        }

        /// <summary>Returns the user of a session that is still valid for the tenant, or null.</summary>
        public async Task<IdentityUser?> GetActiveUserAsync(Guid sessionId, string userId, Guid tenantId, CancellationToken ct = default)
            => (await FindActiveAsync(sessionId, userId, tenantId, ct))?.User;

        private async Task<(IdentityUser User, DateTime? WorkspaceExpiresAtUtc)?> FindActiveAsync(Guid sessionId, string userId, Guid tenantId, CancellationToken ct)
        {
            // A temporary workspace is open to its own visitor only, until its time is up and while the demo offers them.
            var workspace = await _db.SandboxWorkspaces.AsNoTracking().FirstOrDefaultAsync(w => w.TenantId == tenantId, ct);
            if (workspace is not null && !(_demo.OffersSandbox && workspace.IsOpenTo(userId, DateTime.UtcNow)))
            {
                return null;
            }

            var session = await _db.UserSessions.AsNoTracking()
                .FirstOrDefaultAsync(s => s.Id == sessionId && s.UserId == userId && s.TenantId == tenantId && s.RevokedAtUtc == null, ct);
            if (session is null
                || (tenantId == DemoTenant.Id && session.CreatedAtUtc < DateTime.UtcNow - DemoTenant.SessionLifetime)
                || await _users.FindByIdAsync(userId) is not { } user
                || IsBlocked(user)
                || await _membership.GetMembershipIdAsync(userId, tenantId, ct) is not { } membershipId
                || session.SecurityStampHash != Hash(user, membershipId))
            {
                return null;
            }

            return (user, workspace?.ExpiresAtUtc);
        }

        /// <summary>Returns the principal with its current roles and claims, or null when the session is no longer valid.</summary>
        public async Task<ClaimsPrincipal?> ValidateAsync(ClaimsPrincipal? principal, CancellationToken ct = default)
        {
            if (principal is null
                || principal.GetActiveTenantId() is not Guid tenantId
                || GetSessionId(principal) is not Guid sessionId
                || principal.FindFirstValue(ClaimTypes.NameIdentifier) is not { Length: > 0 } userId
                || await FindActiveAsync(sessionId, userId, tenantId, ct) is not { } active)
            {
                return null;
            }

            var refreshed = await _principals.CreateAsync(active.User);
            var identity = (ClaimsIdentity)refreshed.Identity!;
            identity.AddClaims(principal.Claims
                .Where(c => TenantClaims.IsTenantClaim(c.Type) || c.Type == SessionClaim)
                .Select(c => new Claim(c.Type, c.Value)));
            if (active.WorkspaceExpiresAtUtc is DateTime expires)
            {
                identity.AddClaim(new Claim(TenantClaims.SandboxExpires, expires.ToString("O", CultureInfo.InvariantCulture)));
            }

            return refreshed;
        }

        /// <summary>Ends one session, with its refresh tokens. Other sessions of the user are not affected.</summary>
        public async Task RevokeAsync(Guid sessionId, string? ip, CancellationToken ct = default)
        {
            var now = DateTime.UtcNow;
            foreach (var session in await _db.UserSessions.AsTracking().Where(s => s.Id == sessionId && s.RevokedAtUtc == null).ToListAsync(ct))
            {
                session.RevokedAtUtc = now;
            }

            foreach (var token in await _db.RefreshTokens.AsTracking().Where(t => t.SessionId == sessionId && !t.IsRevoked).ToListAsync(ct))
            {
                token.IsRevoked = true;
                token.RevokedAtUtc = now;
                token.RevokedByIp = ip;
            }

            await _db.SaveChangesAsync(ct);
        }

        /// <summary>
        /// True for a lockout set on purpose. The short one after failed passwords only stops new sign-ins:
        /// otherwise anyone who knows an email address could interrupt that user's work.
        /// </summary>
        private bool IsBlocked(IdentityUser user)
            => user.LockoutEnabled && user.LockoutEnd > DateTimeOffset.UtcNow + _users.Options.Lockout.DefaultLockoutTimeSpan;

        private static string Hash(IdentityUser user, string membershipId) => JwtTokenService.HashRefresh($"{user.SecurityStamp}:{membershipId}");
    }
}
