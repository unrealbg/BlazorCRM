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

    public partial class ContactDetails
    {
        [Parameter] 
        public Guid Id { get; set; }

        [Inject] 
        IContactService Service { get; set; } = default!;

        [Inject]
        IAttachmentService Attachments { get; set; } = default!;

        [Inject]
        IJSRuntime Js { get; set; } = default!;

        [Inject]
        RecordLinks Links { get; set; } = default!;

        [Inject]
        NavigationManager Nav { get; set; } = default!;

        Contact? _contact;
        RecordLink? _company;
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
                _contact = await Service.GetByIdAsync(Id);
            }
            catch (KeyNotFoundException)
            {
                _contact = null;
                return;
            }

            _company = (await Links.FindAsync([_contact.CompanyId])).Values.FirstOrDefault();
            _deals = await Links.DealsOfAsync(Id);
            _attachments = (await Attachments.GetForAsync(RelatedToType.Contact, Id)).ToList();
        }

        private async Task DeleteAsync()
        {
            // They cannot be reached without the record. Read again: another tab may have added some.
            foreach (var file in (await Attachments.GetForAsync(RelatedToType.Contact, Id)).ToList())
            {
                await Attachments.DeleteAsync(file.Id);
            }

            await Service.DeleteAsync(Id);
            Nav.NavigateTo("/contacts");
        }

        private async Task SaveAsync()
        {
            if (_contact is null)
            {
                return;
            }

            await Service.UpsertAsync(_contact);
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
                await Attachments.UploadAsync(stream, file.Name, file.ContentType ?? "application/octet-stream", RelatedToType.Contact, Id);
            }
            catch (Exception ex) when (ex is AttachmentStorageException or SandboxLimitException)
            {
                await Js.InvokeVoidAsync("showToast", ex.Message, "error");
                return;
            }

            _attachments = (await Attachments.GetForAsync(RelatedToType.Contact, Id)).ToList();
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
            _attachments = (await Attachments.GetForAsync(RelatedToType.Contact, Id)).ToList();
        }
    }
}
