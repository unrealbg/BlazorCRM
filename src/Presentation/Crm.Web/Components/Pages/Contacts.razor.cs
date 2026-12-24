namespace Crm.Web.Components.Pages
{
    using Crm.Application.Services;
    using Crm.Contracts.Paging;
    using Crm.Domain.Entities;
    using Crm.Web.Services;

    using Microsoft.AspNetCore.Components;

    public partial class Contacts
    {
        const int _pageSize = 15;

        [Inject]
        IContactService ContactService { get; set; } = default!;

        [Inject]
        RecordLinks Links { get; set; } = default!;

        readonly CancellationTokenSource _disposeCts = new();
        List<Contact> _items = [];
        IReadOnlyDictionary<Guid, RecordLink> _companies = new Dictionary<Guid, RecordLink>();
        string? _search;
        string? _appliedSearch;
        string _sort = nameof(Contact.LastName);
        bool _asc = true;
        int _page = 1;
        int _total;
        bool _loading;

        protected override Task OnInitializedAsync() => Reload();

        Task Reload()
        {
            _appliedSearch = _search;
            return GoToAsync(1);
        }

        Task SortBy(string field)
        {
            _asc = _sort != field || !_asc;
            _sort = field;
            return Reload();
        }

        async Task GoToAsync(int page)
        {
            _loading = true;
            try
            {
                var ct = _disposeCts.Token;
                var found = await ContactService.SearchAsync(
                    new PagedRequest { Search = _appliedSearch, Page = page, PageSize = _pageSize, SortBy = _sort, SortDir = _asc ? "asc" : "desc" }, ct);
                var items = found.Items.ToList();
                _companies = await Links.FindAsync(items.Select(c => c.CompanyId), ct);
                (_items, _total, _page) = (items, found.TotalCount, page);
            }
            finally
            {
                _loading = false;
            }
        }

        public void Dispose()
        {
            _disposeCts.Cancel();
            _disposeCts.Dispose();
        }
    }
}
