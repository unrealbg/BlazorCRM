namespace Crm.Application.Dashboard
{
    public sealed record MonthTotal(DateTime Month, decimal Won);

    public sealed record StageTotal(string Name, int Count, decimal Value);

    public sealed record OwnerTotal(Guid? OwnerId, decimal Won);

    /// <summary>
    /// The key figures of a tenant. Amounts are in <see cref="Currency"/>, the one most deals use; deals in
    /// other currencies are counted in <see cref="OtherCurrencyDeals"/> and are not part of any total.
    /// </summary>
    public sealed record DashboardSummary(
        string Currency,
        int OtherCurrencyDeals,
        decimal WonThisMonth,
        decimal WonLastMonth,
        int WonLast90Days,
        int LostLast90Days,
        int OpenDeals,
        decimal OpenValue,
        decimal WeightedValue,
        int OverdueTasks,
        int TasksDueThisWeek,
        IReadOnlyList<MonthTotal> WonByMonth,
        IReadOnlyList<StageTotal> OpenByStage,
        IReadOnlyList<OwnerTotal> TopOwners);

    public interface IDashboardService
    {
        Task<DashboardSummary> GetSummaryAsync(DateTime nowUtc, CancellationToken ct = default);
    }
}
