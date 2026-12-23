namespace Crm.Web.Components
{
    using Microsoft.AspNetCore.Components;

    public partial class Modal
    {
        private ElementReference _panel;
        private bool _open;
        private bool _focus;

        [Parameter]
        public string? Title { get; set; }

        [Parameter]
        public RenderFragment? ChildContent { get; set; }

        [Parameter]
        public RenderFragment? Footer { get; set; }

        /// <summary>The user closed the dialog without an answer.</summary>
        [Parameter]
        public EventCallback OnCancel { get; set; }

        public void Show()
        {
            _open = _focus = true;
            StateHasChanged();
        }

        public void Hide()
        {
            _open = false;
            StateHasChanged();
        }

        protected override async Task OnAfterRenderAsync(bool firstRender)
        {
            if (_open && _focus)
            {
                _focus = false;
                await _panel.FocusAsync();
            }
        }

        public Task Cancel()
        {
            Hide();
            return OnCancel.InvokeAsync();
        }
    }
}
