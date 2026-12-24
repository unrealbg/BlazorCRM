namespace Crm.Web.Components
{
    using Microsoft.AspNetCore.Components;
    using Microsoft.JSInterop;
    using System;
    using System.Threading;
    using System.Threading.Tasks;

    public partial class HeaderBar : IDisposable
    {
        private CancellationTokenSource? _cts;
        private NotificationsPanel? _notificationsPanel;
        private int _unreadCount;

        [Inject] 
        IJSRuntime JS { get; set; } = default!;

        [Inject]
        Crm.Web.Services.ThemeState Theme { get; set; } = default!;

        [Inject]
        Crm.Web.Services.NotificationsService NotificationService { get; set; } = default!;

        [Inject]
        Crm.Web.Services.MobileNavState MobileNav { get; set; } = default!;

        protected override async Task OnInitializedAsync()
        {
            _cts = new CancellationTokenSource();
            NotificationService.Changed += OnNotificationsChanged;
            await UpdateUnreadCountAsync();
        }

        private void OnNotificationsChanged() => InvokeAsync(UpdateUnreadCountAsync);

        private async Task UpdateUnreadCountAsync()
        {
            if (_cts?.Token.IsCancellationRequested ?? true) return;

            try
            {
                _unreadCount = await NotificationService.GetUnreadCountAsync(_cts.Token);
                StateHasChanged();
            }
            catch (OperationCanceledException)
            {
                // Ignore cancellation
            }
        }

        async Task ToggleTheme()
        {
            Theme.Set(!Theme.IsDark);
            await JS.InvokeVoidAsync("setTheme", Theme.IsDark, true);
        }

        async Task OpenQuickCreate()
        {
            await JS.InvokeVoidAsync("openModal", "modalQuickCreate");
        }

        async Task OpenNotifications()
        {
            if (_notificationsPanel != null)
            {
                await _notificationsPanel.OpenPanel();
                await UpdateUnreadCountAsync();
            }
        }

        public void Dispose()
        {
            NotificationService.Changed -= OnNotificationsChanged;
            _cts?.Cancel();
            _cts?.Dispose();
        }
    }
}
