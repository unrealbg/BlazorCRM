namespace Crm.Web.Components
{
    using Microsoft.AspNetCore.Components;

    public partial class ConfirmModal
    {
        private Modal _modal = default!;

        [Parameter]
        public string Title { get; set; } = "Confirm";

        [Parameter]
        public string Message { get; set; } = "Are you sure?";

        [Parameter]
        public string ConfirmText { get; set; } = "Yes";

        [Parameter]
        public string CancelText { get; set; } = "Cancel";

        [Parameter]
        public EventCallback OnConfirmed { get; set; }

        public void Show() => _modal.Show();

        public void Hide() => _modal.Hide();

        private async Task Confirm()
        {
            await OnConfirmed.InvokeAsync();
            Hide();
        }

        private void Cancel() => Hide();
    }
}
