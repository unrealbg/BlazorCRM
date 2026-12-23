namespace Crm.Infrastructure.Notifications
{
    using System;
    using System.Security.Claims;
    using System.Threading.Tasks;
    using Crm.Application.Common.Multitenancy;
    using Microsoft.AspNetCore.Authorization;
    using Microsoft.AspNetCore.Connections.Features;
    using Microsoft.AspNetCore.SignalR;
    using Microsoft.Extensions.Configuration;

    /// <summary>
    /// Push-only hub. Connections join groups derived from their validated claims, never from client input.
    /// </summary>
    [Authorize]
    public class NotificationsHub : Hub
    {
        public const string NotifyMethod = "notify";

        private readonly TimeSpan _lifetime;

        public NotificationsHub(IConfiguration configuration)
            => _lifetime = TimeSpan.FromSeconds(Math.Max(5, configuration.GetValue<int?>("Session:RevalidationSeconds") ?? 300));

        public static string TenantGroup(Guid tenantId) => $"tenant:{tenantId:N}";

        public static string UserGroup(Guid tenantId, string userId) => $"tenant:{tenantId:N}:user:{userId}";

        public override async Task OnConnectedAsync()
        {
            var tenantId = Context.User.GetActiveTenantId();
            var userId = Context.User?.FindFirstValue(ClaimTypes.NameIdentifier);
            if (tenantId is null || string.IsNullOrEmpty(userId))
            {
                Context.Abort();
                return;
            }

            await Groups.AddToGroupAsync(Context.ConnectionId, TenantGroup(tenantId.Value));
            await Groups.AddToGroupAsync(Context.ConnectionId, UserGroup(tenantId.Value, userId));
            CloseAfterLifetime();
            await base.OnConnectedAsync();
        }

        /// <summary>
        /// Groups are decided once per connection, so a connection must not outlive the session check.
        /// Clients with automatic reconnect come back at once, and authenticate again while doing so.
        /// </summary>
        private void CloseAfterLifetime()
        {
            var connection = Context.Features.Get<IConnectionLifetimeNotificationFeature>();
            var expires = DateTime.UtcNow + _lifetime;
            Context.Features.Get<IConnectionHeartbeatFeature>()?.OnHeartbeat(
                state =>
                {
                    if (DateTime.UtcNow >= expires)
                    {
                        ((IConnectionLifetimeNotificationFeature?)state)?.RequestClose();
                    }
                },
                connection!);
        }
    }
}
