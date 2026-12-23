namespace Crm.Web.Components
{
    using Crm.Web.Services;
    using Microsoft.AspNetCore.Components;
    using Microsoft.JSInterop;

    public partial class AppShell
    {
        private ElementReference _drawer;
        private bool _drawerWasOpen;

        [Inject]
        IJSRuntime JS { get; set; } = default!;

        [Inject]
        ThemeState Theme { get; set; } = default!;

        [Inject]
        MobileNavState MobileNav { get; set; } = default!;

        protected override void OnInitialized() => MobileNav.OnChange += OnMobileNavChanged;

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (firstRender)
            {
                Theme.Set(await JS.InvokeAsync<string>("getThemePreference") == "dark");
            }

            var opened = MobileNav.IsOpen && !_drawerWasOpen;
            _drawerWasOpen = MobileNav.IsOpen;
            if (opened)
            {
                await _drawer.FocusAsync();
            }
        }

        private void OnMobileNavChanged() => InvokeAsync(StateHasChanged);

        public void Dispose() => MobileNav.OnChange -= OnMobileNavChanged;
    }
}
