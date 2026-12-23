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

    public partial class DealDetails
    {
        [Parameter] 
        public Guid Id { get; set; }

        [Inject] 
        IDealService Deals { get; set; } = default!;

        [Inject] 
        IAttachmentService Attachments { get; set; } = default!;

        [Inject]
        IJSRuntime Js { get; set; } = default!;

        [Inject] 
        IPipelineService Pipelines { get; set; } = default!;

        [Inject]
        ITenantUserDirectory UserDirectory { get; set; } = default!;

        [Inject]
        RecordLinks Links { get; set; } = default!;

        [Inject]
        NavigationManager Nav { get; set; } = default!;

        Deal? _deal;
        bool _loading = true;
        List<Attachment> _attachments = new();
        List<Stage> _stages = [];
        IReadOnlyDictionary<Guid, RecordLink> _parties = new Dictionary<Guid, RecordLink>();
        string _owner = string.Empty;
        Modal _editModal = default!;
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
                _deal = await Deals.GetByIdAsync(Id);
            }
            catch (KeyNotFoundException)
            {
                _deal = null;
                return;
            }

            var stage = await Pipelines.GetStageByIdAsync(_deal.StageId);
            _stages = stage is null ? [] : (await Pipelines.GetStagesAsync(stage.PipelineId)).OrderBy(s => s.Order).ToList();
            _parties = await Links.FindAsync([_deal.CompanyId, _deal.ContactId]);
            _owner = _deal.OwnerId is null ? "Unassigned" : (await UserDirectory.GetUsersAsync()).FirstOrDefault(u => u.Id == _deal.OwnerId.ToString())?.DisplayName ?? "Former user";
            _attachments = (await Attachments.GetForAsync(RelatedToType.Deal, Id)).ToList();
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
                await Attachments.UploadAsync(stream, file.Name, file.ContentType ?? "application/octet-stream", RelatedToType.Deal, Id);
            }
            catch (Exception ex) when (ex is AttachmentStorageException or SandboxLimitException)
            {
                await Js.InvokeVoidAsync("showToast", ex.Message, "error");
                return;
            }

            _attachments = (await Attachments.GetForAsync(RelatedToType.Deal, Id)).ToList();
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
            _attachments = (await Attachments.GetForAsync(RelatedToType.Deal, Id)).ToList();
        }

        private async Task DeleteAsync()
        {
            // They cannot be reached without the record. Read again: another tab may have added some.
            foreach (var file in (await Attachments.GetForAsync(RelatedToType.Deal, Id)).ToList())
            {
                await Attachments.DeleteAsync(file.Id);
            }

            await Deals.DeleteAsync(Id);
            Nav.NavigateTo("/deals");
        }

        private async Task SaveAsync()
        {
            if (_deal is null)
            {
                return;
            }

            await Deals.UpsertAsync(_deal);
            _editModal.Hide();
            await LoadAsync();
        }
    }
}
