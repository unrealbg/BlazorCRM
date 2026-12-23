namespace Crm.Web.Components.Pages
{
    using Microsoft.AspNetCore.Components;
    using Microsoft.JSInterop;

    using System.Threading.Tasks;

    public partial class Settings : IDisposable
    {
        [Inject] 
        IJSRuntime JS { get; set; } = default!;

        [Inject] 
        Crm.Web.Services.ThemeState Theme { get; set; } = default!;

        // The browser reports its theme only after the first render.
        protected override void OnInitialized() => Theme.OnChange += OnThemeChanged;

        private void OnThemeChanged() => InvokeAsync(StateHasChanged);

        public void Dispose() => Theme.OnChange -= OnThemeChanged;

        async Task ToggleTheme()
        {
            var next = !Theme.IsDark;
            Theme.Set(next);
            await JS.InvokeVoidAsync("setTheme", next, true);
        }
    }
}