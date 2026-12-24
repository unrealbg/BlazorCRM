namespace Crm.Web.Components.Pages
{
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Services;
    using Crm.Contracts.Paging;
    using Crm.Domain.Entities;
    using Crm.UI.Components;
    using Crm.Web.Services;

    using Microsoft.AspNetCore.Components;

    public partial class Deals
    {
        [Inject]
        IPipelineService PipelineService { get; set; } = default!;

        [Inject]
        IDealService DealService { get; set; } = default!;

        [Inject]
        ITenantUserDirectory UserDirectory { get; set; } = default!;

        [Inject]
        RecordLinks Links { get; set; } = default!;

        readonly CancellationTokenSource _disposeCts = new();
        bool _loading = true;
        List<Pipeline> _pipelines = [];
        List<Stage> _stages = [];
        Dictionary<Guid, List<Deal>> _dealsByStage = [];
        IReadOnlyDictionary<Guid, RecordLink> _parties = new Dictionary<Guid, RecordLink>();
        IReadOnlyList<TenantUser> _users = [];
        Guid _selectedPipelineId;
        int _total;
        Guid? _draggingDealId;
        Guid? _hoveredStageId;
        bool _drawerOpen;
        Deal? _editDeal;
        Deal? _moveDeal;
        Modal? _moveModal;

        protected override async Task OnInitializedAsync()
        {
            _pipelines = (await PipelineService.GetPipelinesAsync(ct: _disposeCts.Token)).ToList();
            _selectedPipelineId = _pipelines.FirstOrDefault()?.Id ?? Guid.Empty;
            await Reload();
        }

        async Task SelectPipelineAsync(ChangeEventArgs e)
        {
            if (Guid.TryParse(e.Value?.ToString(), out var id))
            {
                _selectedPipelineId = id;
                await Reload();
            }
        }

        async Task Reload()
        {
            _loading = true;
            try
            {
                var ct = _disposeCts.Token;
                if (_selectedPipelineId == Guid.Empty)
                {
                    _stages = [];
                    _dealsByStage = [];
                    return;
                }

                var stages = (await PipelineService.GetStagesAsync(_selectedPipelineId, ct)).OrderBy(s => s.Order).ToList();
                var found = await DealService.GetPageAsync(
                    new PagedRequest { Page = 1, PageSize = 200, SortBy = nameof(Deal.Amount), SortDir = "desc" },
                    pipelineId: _selectedPipelineId,
                    ct: ct);
                var deals = found.Items.ToList();
                _total = found.TotalCount;
                _users = await UserDirectory.GetUsersAsync(ct);
                _parties = await Links.FindAsync(deals.SelectMany(d => new[] { d.CompanyId, d.ContactId }), ct);
                _dealsByStage = stages.ToDictionary(s => s.Id, s => deals.Where(d => d.StageId == s.Id).ToList());
                _stages = stages;
            }
            finally
            {
                _loading = false;
            }
        }

        async Task OpenDrawer(Deal deal)
        {
            _editDeal = await DealService.GetByIdAsync(deal.Id, _disposeCts.Token);
            _drawerOpen = true;
        }

        void CloseDrawer() => _drawerOpen = false;

        async Task SaveQuickEditAsync()
        {
            if (_editDeal is null)
            {
                return;
            }

            await DealService.UpsertAsync(_editDeal, _disposeCts.Token);
            _drawerOpen = false;
            await Reload();
        }

        void OnDragStart(Deal d) => _draggingDealId = d.Id;

        void OnDragEnter(Guid stageId) => _hoveredStageId = stageId;

        void OnDragEnd() => (_draggingDealId, _hoveredStageId) = (null, null);

        async Task OnDropAsync(Guid targetStageId)
        {
            if (_draggingDealId is { } dealId)
            {
                OnDragEnd();
                await MoveAsync(dealId, targetStageId);
            }
        }

        void OpenMoveSheet(Deal deal)
        {
            _moveDeal = deal;
            _moveModal?.Show();
        }

        /// <summary>Moves a deal without dragging, for touch screens and the keyboard.</summary>
        async Task MoveDealToStageMobileAsync(Deal deal, Guid targetStageId)
        {
            _moveModal?.Hide();
            if (deal.StageId != targetStageId)
            {
                await MoveAsync(deal.Id, targetStageId);
            }
        }

        async Task MoveAsync(Guid dealId, Guid targetStageId)
        {
            var from = _dealsByStage.Values.FirstOrDefault(deals => deals.Any(d => d.Id == dealId));
            var deal = from?.First(d => d.Id == dealId);
            if (deal?.StageId == targetStageId)
            {
                return;
            }

            if (!await DealService.MoveToStageAsync(dealId, targetStageId, _disposeCts.Token))
            {
                await Reload();
                return;
            }

            if (deal is not null && _dealsByStage.TryGetValue(targetStageId, out var to))
            {
                from!.Remove(deal);
                deal.StageId = targetStageId;
                to.Insert(0, deal);
            }
        }

        string Summary
        {
            get
            {
                var shown = _dealsByStage.Values.Sum(d => d.Count);
                return shown < _total ? $"The {shown} largest of {_total} deals" : $"{shown} deals";
            }
        }

        static string Total(List<Deal> deals)
            => string.Join(" + ", deals.GroupBy(d => d.Currency.ToUpperInvariant()).Select(g => Money.Short(g.Sum(d => d.Amount), g.Key)));

        string PartyName(Deal d)
            => new[] { d.CompanyId, d.ContactId }.OfType<Guid>().Select(id => _parties.GetValueOrDefault(id)?.Title).FirstOrDefault(name => name is not null) ?? "No company";

        string OwnerName(Guid? ownerId)
            => ownerId is null ? "Unassigned" : _users.FirstOrDefault(u => u.Id == ownerId.ToString())?.DisplayName ?? "Former user";

        public void Dispose()
        {
            _disposeCts.Cancel();
            _disposeCts.Dispose();
        }
    }
}
