namespace Crm.Web.Components.Pages
{
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Services;
    using Crm.Domain.Entities;
    using Crm.Domain.Enums;
    using Crm.Infrastructure.Files;
    using Crm.Web.Components;
    using Crm.Web.Services;

    using Microsoft.AspNetCore.Components;
    using Microsoft.AspNetCore.Components.Forms;
    using Microsoft.JSInterop;

    public partial class CompanyDetails
    {
        [Parameter] 
        public Guid Id { get; set; }

        [Inject] 
        ICompanyService Service { get; set; } = default!;

        [Inject]
        IAttachmentService Attachments { get; set; } = default!;

        [Inject]
        IJSRuntime Js { get; set; } = default!;

        [Inject]
        RecordLinks Links { get; set; } = default!;

        [Inject]
        NavigationManager Nav { get; set; } = default!;

        Company? _company;
        IReadOnlyList<RecordLink> _contacts = [];
        IReadOnlyList<RecordLink> _deals = [];
        bool _loading = true;
        Modal _editModal = default!;
        List<Attachment> _attachments = new();
        ConfirmModal _confirm = default!;
        Guid _pendingAttachmentId;

        protected override async Task OnParametersSetAsync()
        {
            _loading = true;
            try
            {
                await LoadAsync();
            }
            finally
            {
                _loading = false;
            }
        }

        private async Task LoadAsync()
        {
            try
            {
                _company = await Service.GetByIdAsync(Id);
            }
            catch (KeyNotFoundException)
            {
                _company = null;
                return;
            }

            _contacts = await Links.ContactsOfAsync(Id);
            _deals = await Links.DealsOfAsync(Id);
            _attachments = (await Attachments.GetForAsync(RelatedToType.Company, Id)).ToList();
        }

        private async Task DeleteAsync()
        {
            // They cannot be reached without the record. Read again: another tab may have added some.
            foreach (var file in (await Attachments.GetForAsync(RelatedToType.Company, Id)).ToList())
            {
                await Attachments.DeleteAsync(file.Id);
            }

            await Service.DeleteAsync(Id);
            Nav.NavigateTo("/companies");
        }

        private async Task SaveAsync()
        {
            if (_company is null)
            {
                return;
            }

            await Service.UpsertAsync(_company);
            _editModal.Hide();
            await LoadAsync();
        }

        private async Task OnUpload(InputFileChangeEventArgs e)
        {
            var file = e.File;
            if (file is null)
            {
                return;
            }

            using var stream = file.OpenReadStream(long.MaxValue);
            try
            {
                await Attachments.UploadAsync(stream, file.Name, file.ContentType ?? "application/octet-stream", RelatedToType.Company, Id);
            }
            catch (Exception ex) when (ex is AttachmentStorageException or SandboxLimitException)
            {
                await Js.InvokeVoidAsync("showToast", ex.Message, "error");
                return;
            }

            _attachments = (await Attachments.GetForAsync(RelatedToType.Company, Id)).ToList();
        }

        private void AskDeleteAttachment(Guid id)
        {
            _pendingAttachmentId = id;
            _confirm.Show();
        }

        private async Task ConfirmDeleteAttachmentAsync()
        {
            if (_pendingAttachmentId == Guid.Empty)
            {
                return;
            }

            await Attachments.DeleteAsync(_pendingAttachmentId);
            _pendingAttachmentId = Guid.Empty;
            _attachments = (await Attachments.GetForAsync(RelatedToType.Company, Id)).ToList();
        }
    }
}
