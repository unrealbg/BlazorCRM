namespace Crm.UI.Components.Base
{
    using Microsoft.AspNetCore.Components;

    using System.Threading.Tasks;

    public partial class UiDrawer
    {
        [Parameter]
        public bool Open { get; set; }

        [Parameter]
        public EventCallback<bool> OpenChanged { get; set; }

        [Parameter]
        public string? Title { get; set; }

        [Parameter]
        public RenderFragment? ChildContent { get; set; }

        [Parameter]
        public RenderFragment? Footer { get; set; }

        private ElementReference _panel;
        private bool _wasOpen;

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            var opened = Open && !_wasOpen;
            _wasOpen = Open;
            if (opened)
            {
                await _panel.FocusAsync();
            }
        }

        private async Task Close()
        {
            if (OpenChanged.HasDelegate)
            {
                await OpenChanged.InvokeAsync(false);
                return;
            }

            Open = false;
        }
    }
}