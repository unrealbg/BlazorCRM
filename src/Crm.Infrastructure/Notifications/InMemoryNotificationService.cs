namespace Crm.Infrastructure.Notifications
{
    using Crm.Application.Notifications;
    using Microsoft.AspNetCore.SignalR;

    public sealed class InMemoryNotificationService : INotificationService
    {
        private const int MaxPerTenant = 100;

        private readonly IHubContext<NotificationsHub> _hub;
        private readonly Dictionary<Guid, LinkedList<Entry>> _byTenant = new();
        private readonly List<Subscription> _subscriptions = new();
        private readonly object _lock = new();

        public InMemoryNotificationService(IHubContext<NotificationsHub> hub) => _hub = hub;

        public async Task PublishAsync(Guid tenantId, string? userId, string title, string message, string severity = "Info", CancellationToken ct = default)
        {
            if (tenantId == Guid.Empty)
            {
                throw new ArgumentException("A notification must belong to a tenant.", nameof(tenantId));
            }

            var entry = new Entry(new NotificationItem(Guid.NewGuid(), title, message, severity, DateTime.UtcNow, false), userId);
            Subscription[] receivers;
            lock (_lock)
            {
                if (!_byTenant.TryGetValue(tenantId, out var items))
                {
                    _byTenant[tenantId] = items = new LinkedList<Entry>();
                }

                items.AddFirst(entry);
                while (items.Count > MaxPerTenant)
                {
                    items.RemoveLast();
                }

                receivers = _subscriptions.Where(s => s.Audience.TenantId == tenantId && entry.IsVisibleTo(s.Audience.UserId)).ToArray();
            }

            foreach (var receiver in receivers)
            {
                receiver.OnReceived(entry.Item);
            }

            var group = userId is null ? NotificationsHub.TenantGroup(tenantId) : NotificationsHub.UserGroup(tenantId, userId);
            await _hub.Clients.Group(group).SendAsync(NotificationsHub.NotifyMethod, new { title, body = message, severity }, ct);
        }

        public Task<IReadOnlyList<NotificationItem>> GetRecentAsync(NotificationAudience audience, int take = 20, CancellationToken ct = default)
        {
            lock (_lock)
            {
                return Task.FromResult<IReadOnlyList<NotificationItem>>(
                    VisibleTo(audience).Take(take).Select(e => e.Item with { IsRead = e.ReadBy.Contains(audience.UserId) }).ToList());
            }
        }

        public Task MarkAsReadAsync(NotificationAudience audience, Guid id, CancellationToken ct = default)
        {
            lock (_lock)
            {
                VisibleTo(audience).FirstOrDefault(e => e.Item.Id == id)?.ReadBy.Add(audience.UserId);
            }

            return Task.CompletedTask;
        }

        public Task<int> GetUnreadCountAsync(NotificationAudience audience, CancellationToken ct = default)
        {
            lock (_lock)
            {
                return Task.FromResult(VisibleTo(audience).Count(e => !e.ReadBy.Contains(audience.UserId)));
            }
        }

        public IDisposable Subscribe(NotificationAudience audience, Action<NotificationItem> onReceived)
        {
            var subscription = new Subscription(this, audience, onReceived);
            lock (_lock)
            {
                _subscriptions.Add(subscription);
            }

            return subscription;
        }

        private IEnumerable<Entry> VisibleTo(NotificationAudience audience)
            => _byTenant.TryGetValue(audience.TenantId, out var items)
                ? items.Where(e => e.IsVisibleTo(audience.UserId))
                : Enumerable.Empty<Entry>();

        private sealed record Entry(NotificationItem Item, string? UserId)
        {
            public HashSet<string> ReadBy { get; } = new(StringComparer.Ordinal);

            public bool IsVisibleTo(string userId) => UserId is null || string.Equals(UserId, userId, StringComparison.Ordinal);
        }

        private sealed class Subscription(InMemoryNotificationService owner, NotificationAudience audience, Action<NotificationItem> onReceived) : IDisposable
        {
            public NotificationAudience Audience { get; } = audience;

            public Action<NotificationItem> OnReceived { get; } = onReceived;

            public void Dispose()
            {
                lock (owner._lock)
                {
                    owner._subscriptions.Remove(this);
                }
            }
        }
    }
}
