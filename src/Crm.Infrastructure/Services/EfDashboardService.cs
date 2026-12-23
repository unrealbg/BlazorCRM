namespace Crm.Infrastructure.Services
{
    using Crm.Application.Dashboard;
    using Crm.Domain.Enums;
    using Crm.Infrastructure.Persistence;
    using Microsoft.EntityFrameworkCore;
    using TaskStatus = Crm.Domain.Enums.TaskStatus;

    public sealed class EfDashboardService(IDbContextFactory<CrmDbContext> contexts) : IDashboardService
    {
        private const int Months = 12;

        public async Task<DashboardSummary> GetSummaryAsync(DateTime nowUtc, CancellationToken ct = default)
        {
            await using var db = contexts.CreateDbContext();
            var today = DateTime.SpecifyKind(nowUtc.Date, DateTimeKind.Utc);
            var month = new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc);
            var firstMonth = month.AddMonths(1 - Months);
            var quarter = today.AddDays(-90);

            var currencies = await db.Deals.AsNoTracking()
                .GroupBy(d => d.Currency.ToUpper())
                .Select(g => new { Currency = g.Key, Count = g.Count() })
                .OrderByDescending(g => g.Count).ThenBy(g => g.Currency)
                .ToListAsync(ct);
            var currency = currencies.FirstOrDefault()?.Currency ?? string.Empty;
            var deals = db.Deals.AsNoTracking().Where(d => d.Currency.ToUpper() == currency);
            var open = deals.Where(d => d.Status == DealStatus.Open);
            var won = deals.Where(d => d.Status == DealStatus.Won && d.CloseDate >= firstMonth && d.CloseDate <= nowUtc);

            var wonByMonth = await won
                .GroupBy(d => new { d.CloseDate!.Value.Year, d.CloseDate!.Value.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Sum = g.Sum(d => d.Amount) })
                .ToListAsync(ct);
            var months = Enumerable.Range(0, Months)
                .Select(i => firstMonth.AddMonths(i))
                .Select(m => new MonthTotal(m, wonByMonth.FirstOrDefault(w => w.Year == m.Year && w.Month == m.Month)?.Sum ?? 0))
                .ToList();

            var topOwners = await won
                .GroupBy(d => d.OwnerId)
                .Select(g => new { OwnerId = g.Key, Sum = g.Sum(d => d.Amount) })
                .OrderByDescending(g => g.Sum)
                .Take(5)
                .ToListAsync(ct);

            var closed = await deals
                .Where(d => (d.Status == DealStatus.Won || d.Status == DealStatus.Lost) && d.CloseDate >= quarter && d.CloseDate <= nowUtc)
                .GroupBy(d => d.Status)
                .Select(g => new { Status = g.Key, Count = g.Count() })
                .ToListAsync(ct);

            var stages = await (
                from d in open
                join s in db.Stages.AsNoTracking() on d.StageId equals s.Id
                group d by new { s.Order, s.Name } into g
                orderby g.Key.Order, g.Key.Name
                select new { g.Key.Name, Count = g.Count(), Value = g.Sum(d => d.Amount), Weighted = g.Sum(d => d.Amount * d.Probability / 100) })
                .ToListAsync(ct);

            var unfinished = db.Tasks.AsNoTracking().Where(t => t.Status == TaskStatus.Todo || t.Status == TaskStatus.InProgress);
            var weekEnd = today.AddDays(7);

            return new DashboardSummary(
                currency,
                currencies.Skip(1).Sum(c => c.Count),
                months[^1].Won,
                months[^2].Won,
                closed.FirstOrDefault(c => c.Status == DealStatus.Won)?.Count ?? 0,
                closed.FirstOrDefault(c => c.Status == DealStatus.Lost)?.Count ?? 0,
                stages.Sum(s => s.Count),
                stages.Sum(s => s.Value),
                stages.Sum(s => s.Weighted),
                await unfinished.CountAsync(t => t.DueAt < nowUtc, ct),
                await unfinished.CountAsync(t => t.DueAt >= nowUtc && t.DueAt < weekEnd, ct),
                months,
                stages.Select(s => new StageTotal(s.Name, s.Count, s.Value)).ToList(),
                topOwners.Select(o => new OwnerTotal(o.OwnerId, o.Sum)).ToList());
        }
    }
}
