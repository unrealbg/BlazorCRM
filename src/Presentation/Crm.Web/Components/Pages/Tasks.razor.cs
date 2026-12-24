namespace Crm.Web.Components.Pages
{
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Services;
    using Crm.Contracts.Paging;
    using Crm.Domain.Entities;
    using Crm.Domain.Enums;
    using Crm.Web.Services;

    using Microsoft.AspNetCore.Components;

    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading.Tasks;

    using TaskStatusDomain = Crm.Domain.Enums.TaskStatus;

    public partial class Tasks
    {
        [Inject] 
        ITaskService Service { get; set; } = default!;

        [Inject] 
        ITenantUserDirectory UserDirectory { get; set; } = default!;

        [Inject]
        RecordLinks Links { get; set; } = default!;

        bool _loading = true;
        int _total;
        string? _filter;
        string? _ownerFilter;
        string? _priority;
        string? _status;
        List<TaskItem> _items = new();
        IReadOnlyList<TenantUser> _users = [];
        IReadOnlyDictionary<Guid, RecordLink> _links = new Dictionary<Guid, RecordLink>();

        bool IsFiltered => new[] { _filter, _ownerFilter, _priority, _status }.Any(f => !string.IsNullOrWhiteSpace(f));

        protected override async Task OnInitializedAsync() => await Reload();

        private async Task Reload()
        {
            _loading = true;
            try
            {
                _users = await UserDirectory.GetUsersAsync();

                Guid? ownerId = null;
                if (!string.IsNullOrEmpty(_ownerFilter) && Guid.TryParse(_ownerFilter, out var parsedOwner))
                {
                    ownerId = parsedOwner;
                }

                TaskPriority? priority = null;
                if (!string.IsNullOrEmpty(_priority) && Enum.TryParse<TaskPriority>(_priority, out var pr))
                {
                    priority = pr;
                }

                TaskStatusDomain? status = null;
                if (!string.IsNullOrEmpty(_status) && Enum.TryParse<TaskStatusDomain>(_status, out var st))
                {
                    status = st;
                }

                var res = await Service.SearchAsync(new PagedRequest
                {
                    Search = _filter,
                    Page = 1,
                    PageSize = 200,
                    SortBy = nameof(TaskItem.DueAt),
                    SortDir = "asc"
                }, ownerId, priority, status, null, null);
                var items = res.Items.ToList();
                _links = await Links.FindAsync(items.Select(t => t.RelatedId));
                (_items, _total) = (items, res.TotalCount);
            }
            finally
            {
                _loading = false;
            }
        }

        /// <summary>Changes one field of the stored task: the row on screen may be older than what others have saved.</summary>
        private async Task UpdateAsync(TaskItem shown, Action<TaskItem> change)
        {
            var current = await Service.GetByIdAsync(shown.Id);
            change(current);
            await Service.UpsertAsync(current);
        }

        private async Task ChangeStatus(TaskItem t, string? value)
        {
            if (!Enum.TryParse<TaskStatusDomain>(value, out var st))
            {
                return;
            }

            await UpdateAsync(t, current => current.Status = st);
            await Reload();
        }

        private async Task ChangeOwner(TaskItem t, string? userId)
        {
            await UpdateAsync(t, current => current.OwnerId = string.IsNullOrEmpty(userId) ? null : Guid.Parse(userId));
            await Reload();
        }

        string OwnerName(Guid? ownerId)
        {
            if (ownerId is null)
            {
                return "Unassigned";
            }

            var id = ownerId.Value.ToString();
            var u = _users.FirstOrDefault(x => x.Id == id);
            return u is null ? "Former user" : u.DisplayName;
        }
    }
}