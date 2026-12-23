namespace Crm.Web.Services
{
    using Crm.Infrastructure.Persistence;
    using Crm.UI.Components;
    using Microsoft.EntityFrameworkCore;

    public sealed record RecordLink(Guid Id, string Href, string Title, string? Detail = null);

    /// <summary>Names of related records of the current tenant, read in one step instead of one by one.</summary>
    public sealed class RecordLinks(IDbContextFactory<CrmDbContext> contexts)
    {
        private const int MaxPerList = 20;

        /// <summary>Finds companies, contacts and deals by identifier. Unknown and foreign ones are left out.</summary>
        public async Task<IReadOnlyDictionary<Guid, RecordLink>> FindAsync(IEnumerable<Guid?> ids, CancellationToken ct = default)
        {
            var wanted = ids.OfType<Guid>().Distinct().ToArray();
            if (wanted.Length == 0)
            {
                return new Dictionary<Guid, RecordLink>();
            }

            await using var db = contexts.CreateDbContext();
            var companies = await db.Companies.AsNoTracking().Where(c => wanted.Contains(c.Id)).Select(c => new RecordLink(c.Id, $"/companies/{c.Id}", c.Name, null)).ToListAsync(ct);
            var contacts = await db.Contacts.AsNoTracking().Where(c => wanted.Contains(c.Id)).Select(c => new RecordLink(c.Id, $"/contacts/{c.Id}", $"{c.FirstName} {c.LastName}", null)).ToListAsync(ct);
            var deals = await db.Deals.AsNoTracking().Where(d => wanted.Contains(d.Id)).Select(d => new RecordLink(d.Id, $"/deals/{d.Id}", d.Title, null)).ToListAsync(ct);
            return companies.Concat(contacts).Concat(deals).ToDictionary(l => l.Id);
        }

        public async Task<IReadOnlyList<RecordLink>> ContactsOfAsync(Guid companyId, CancellationToken ct = default)
        {
            await using var db = contexts.CreateDbContext();
            return await db.Contacts.AsNoTracking()
                .Where(c => c.CompanyId == companyId)
                .OrderBy(c => c.LastName).ThenBy(c => c.FirstName).ThenBy(c => c.Id)
                .Take(MaxPerList)
                .Select(c => new RecordLink(c.Id, $"/contacts/{c.Id}", $"{c.FirstName} {c.LastName}", c.Position))
                .ToListAsync(ct);
        }

        /// <summary>Deals of a company or a contact, the latest first.</summary>
        public async Task<IReadOnlyList<RecordLink>> DealsOfAsync(Guid companyOrContactId, CancellationToken ct = default)
        {
            await using var db = contexts.CreateDbContext();
            return await db.Deals.AsNoTracking()
                .Where(d => d.CompanyId == companyOrContactId || d.ContactId == companyOrContactId)
                .OrderByDescending(d => d.CloseDate ?? DateTime.MaxValue).ThenBy(d => d.Id)
                .Take(MaxPerList)
                .Select(d => new RecordLink(d.Id, $"/deals/{d.Id}", d.Title, $"{Money.Format(d.Amount, d.Currency)} · {d.Status}"))
                .ToListAsync(ct);
        }
    }
}
