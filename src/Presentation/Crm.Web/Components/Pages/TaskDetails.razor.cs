namespace Crm.Web.Components.Pages
{
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Services;
    using Crm.Domain.Entities;
    using Crm.Web.Components;
    using Crm.Web.Services;

    using Microsoft.AspNetCore.Components;

    using System;
    using System.Threading.Tasks;

    using TaskStatusDomain = Crm.Domain.Enums.TaskStatus;

    public partial class TaskDetails
    {
        [Parameter] 
        public Guid Id { get; set; }

        [Inject] 
        ITaskService Service { get; set; } = default!;

        [Inject]
        ITenantUserDirectory UserDirectory { get; set; } = default!;

        [Inject]
        RecordLinks Links { get; set; } = default!;

        [Inject]
        NavigationManager Nav { get; set; } = default!;

        TaskItem? _task;
        RecordLink? _related;
        string _owner = string.Empty;
        bool _loading = true;
        string _status = TaskStatusDomain.Todo.ToString();
        DateTime? _dueLocal;
        Modal _editModal = default!;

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
                _task = await Service.GetByIdAsync(Id);
            }
            catch (KeyNotFoundException)
            {
                _task = null;
                return;
            }

            _status = _task.Status.ToString();
            _dueLocal = _task.DueAt?.ToLocalTime();
            _related = (await Links.FindAsync([_task.RelatedId])).Values.FirstOrDefault();
            _owner = _task.OwnerId is null ? "Unassigned" : (await UserDirectory.GetUsersAsync()).FirstOrDefault(u => u.Id == _task.OwnerId.ToString())?.DisplayName ?? "Former user";
        }

        private async Task DeleteAsync()
        {
            await Service.DeleteAsync(Id);
            Nav.NavigateTo("/tasks");
        }

        private async Task SaveAsync()
        {
            if (_task is null)
            {
                return;
            }

            if (Enum.TryParse<TaskStatusDomain>(_status, out var st))
            {
                _task.Status = st;
            }

            _task.DueAt = _dueLocal is DateTime dt ? DateTime.SpecifyKind(dt, DateTimeKind.Local).ToUniversalTime() : null;
            await Service.UpsertAsync(_task);
            _editModal.Hide();
            await LoadAsync();
        }
    }
}
