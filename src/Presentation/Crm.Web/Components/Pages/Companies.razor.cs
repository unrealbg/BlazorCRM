namespace Crm.Web.Components.Pages
{
    using Crm.Application.Companies.Queries;
    using Crm.Contracts.Paging;
    using Crm.Domain.Entities;

    using MediatR;

    using Microsoft.AspNetCore.Components;

    public partial class Companies
    {
        const int _pageSize = 15;

        [Inject]
        IMediator Mediator { get; set; } = default!;

        readonly CancellationTokenSource _disposeCts = new();
        List<CompanyListItem> _items = [];
        string[] _industries = [];
        string? _search;
        string? _appliedSearch;
        string? _industry;
        string _sort = nameof(Company.Name);
        bool _asc = true;
        int _page = 1;
        int _total;
        bool _loading;

        protected override async Task OnInitializedAsync()
        {
            _industries = await Mediator.Send(new DistinctIndustries(null), _disposeCts.Token);
            await Reload();
        }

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
                var found = await Mediator.Send(
                    new SearchCompanies(new PagedRequest { Search = _appliedSearch, Page = page, PageSize = _pageSize, SortBy = _sort, SortDir = _asc ? "asc" : "desc" }, _industry),
                    _disposeCts.Token);
                (_items, _total, _page) = (found.Items.ToList(), found.TotalCount, page);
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
