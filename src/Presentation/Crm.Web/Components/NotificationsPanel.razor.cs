namespace Crm.Web.Components
{
    using Crm.Application.Notifications;
    using Crm.Web.Services;
    using Microsoft.AspNetCore.Components;
    using Microsoft.JSInterop;
    using System;
    using System.Collections.Generic;
    using System.Threading;
    using System.Threading.Tasks;

    public partial class NotificationsPanel : IDisposable
    {
        private CancellationTokenSource? _cts;

        [Inject]
        public NotificationsService NotificationService { get; set; } = default!;

        [Inject]
        public IJSRuntime JS { get; set; } = default!;

        public List<NotificationItem> Notifications { get; set; } = new();
        public int UnreadCount { get; set; }

        protected override async Task OnInitializedAsync()
        {
            _cts = new CancellationTokenSource();

            NotificationService.Changed += OnNotificationsChanged;
            NotificationService.Start();

            await LoadNotificationsAsync();
        }

        private void OnNotificationsChanged()
        {
            InvokeAsync(async () =>
            {
                await LoadNotificationsAsync();
                StateHasChanged();
            });
        }

        private async Task LoadNotificationsAsync()
        {
            if (_cts?.Token.IsCancellationRequested ?? true) return;

            try
            {
                var items = await NotificationService.GetRecentAsync(50, _cts.Token);
                Notifications = items.ToList();
                UnreadCount = await NotificationService.GetUnreadCountAsync(_cts.Token);
            }
            catch (OperationCanceledException)
            {
                // Ignore cancellation
            }
        }

        public async Task OpenPanel()
        {
            await LoadNotificationsAsync();
            await JS.InvokeVoidAsync("openModal", "notificationsPanel");
            StateHasChanged();
        }

        private async Task ClosePanel()
        {
            await JS.InvokeVoidAsync("closeModal", "notificationsPanel");
        }

        private async Task MarkAsRead(Guid id)
        {
            if (_cts?.Token.IsCancellationRequested ?? true) return;

            try
            {
                await NotificationService.MarkAsReadAsync(id, _cts.Token);
                await LoadNotificationsAsync();
                StateHasChanged();
            }
            catch (OperationCanceledException)
            {
                // Ignore cancellation
            }
        }

        private string FormatTimestamp(DateTime utc)
        {
            var local = utc.ToLocalTime();
            var diff = DateTime.Now - local;

            if (diff.TotalMinutes < 1)
            {
                return "Just now";
            }

            if (diff.TotalMinutes < 60)
            {
                return $"{(int)diff.TotalMinutes}m ago";
            }

            if (diff.TotalHours < 24)
            {
                return $"{(int)diff.TotalHours}h ago";
            }

            if (diff.TotalDays < 7)
            {
                return $"{(int)diff.TotalDays}d ago";
            }

            return local.ToString("MMM d, yyyy");
        }

        public void Dispose()
        {
            NotificationService.Changed -= OnNotificationsChanged;
            _cts?.Cancel();
            _cts?.Dispose();
        }
    }
}
