namespace Crm.Application.Notifications
{
    public record NotificationItem(Guid Id, string Title, string Message, string Severity, DateTime CreatedAtUtc, bool IsRead);

    /// <summary>The reader of notifications: one user inside one tenant.</summary>
    public sealed record NotificationAudience(Guid TenantId, string UserId);

    public interface INotificationService
    {
        /// <summary>
        /// Stores and pushes a notification to a single user, or to every user of the tenant when
        /// <paramref name="userId"/> is null. There is no way to address more than one tenant.
        /// </summary>
        Task PublishAsync(Guid tenantId, string? userId, string title, string message, string severity = "Info", CancellationToken ct = default);

        /// <summary>Like PublishAsync, but does nothing while a notification with the same key is still stored.</summary>
        Task PublishOnceAsync(Guid tenantId, string? userId, string key, string title, string message, string severity = "Info", CancellationToken ct = default);

        /// <summary>Drops everything that is stored for a tenant that no longer exists.</summary>
        void Forget(Guid tenantId);

        Task<IReadOnlyList<NotificationItem>> GetRecentAsync(NotificationAudience audience, int take = 20, CancellationToken ct = default);

        Task MarkAsReadAsync(NotificationAudience audience, Guid id, CancellationToken ct = default);

        Task<int> GetUnreadCountAsync(NotificationAudience audience, CancellationToken ct = default);

        /// <summary>Raises <paramref name="onReceived"/> for notifications the audience may see, until disposed.</summary>
        IDisposable Subscribe(NotificationAudience audience, Action<NotificationItem> onReceived);
    }
}
