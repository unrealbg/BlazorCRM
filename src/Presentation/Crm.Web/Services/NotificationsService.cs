namespace Crm.Web.Services;

using System.Security.Claims;
using Crm.Application.Common.Abstractions;
using Crm.Application.Common.Multitenancy;
using Crm.Application.Notifications;

/// <summary>
/// Notifications of the user behind the current circuit. The components run on the server, so they
/// subscribe in process; the SignalR hub serves external clients.
/// </summary>
public sealed class NotificationsService : IDisposable
{
    private readonly INotificationService _notifications;
    private readonly ICurrentPrincipal _principal;
    private IDisposable? _subscription;

    public NotificationsService(INotificationService notifications, ICurrentPrincipal principal)
    {
        _notifications = notifications;
        _principal = principal;
    }

    /// <summary>Raised when a notification arrives and when one is marked as read.</summary>
    public event Action? Changed;

    private NotificationAudience? Audience
        => _principal.User.GetActiveTenantId() is Guid tenantId && _principal.User?.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } userId
            ? new NotificationAudience(tenantId, userId)
            : null;

    public void Start()
    {
        if (_subscription is null && Audience is { } audience)
        {
            _subscription = _notifications.Subscribe(audience, _ => Changed?.Invoke());
        }
    }

    public async Task<IReadOnlyList<NotificationItem>> GetRecentAsync(int take, CancellationToken ct)
        => Audience is { } audience ? await _notifications.GetRecentAsync(audience, take, ct) : [];

    public async Task<int> GetUnreadCountAsync(CancellationToken ct)
        => Audience is { } audience ? await _notifications.GetUnreadCountAsync(audience, ct) : 0;

    public async Task MarkAsReadAsync(Guid id, CancellationToken ct)
    {
        if (Audience is { } audience)
        {
            await _notifications.MarkAsReadAsync(audience, id, ct);
            Changed?.Invoke();
        }
    }

    public void Dispose() => _subscription?.Dispose();
}
