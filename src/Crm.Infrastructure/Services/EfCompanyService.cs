namespace Crm.Infrastructure.Services
{
    using System.Text;
    using Crm.Application.Files;
    using Crm.Application.Services;
    using Crm.Contracts.Paging;
    using Crm.Domain.Entities;
    using Crm.Domain.Enums;
    using Crm.Infrastructure.Persistence;
    using Microsoft.EntityFrameworkCore;

    public class EfCompanyService : ICompanyService
    {
        private readonly IDbContextFactory<CrmDbContext> _contexts;
        private readonly IFileStorage _storage;

        public EfCompanyService(IDbContextFactory<CrmDbContext> contexts, IFileStorage storage)
        {
            _contexts = contexts;
            _storage = storage;
        }

        public async Task<PagedResult<Crm.Application.Companies.Queries.CompanyListItem>> SearchAsync(
            PagedRequest request,
            string? industry,
            CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            IQueryable<Company> q = db.Companies.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(request.Search))
            {
                var s = request.Search.Trim().ToLowerInvariant();
                q = q.Where(c =>
                    c.Name.ToLower().Contains(s) ||
                    (c.Industry != null && c.Industry.ToLower().Contains(s)) ||
                    (c.Address != null && c.Address.ToLower().Contains(s))
                );
            }

            if (!string.IsNullOrWhiteSpace(industry))
            {
                q = q.Where(c => c.Industry != null && c.Industry == industry);
            }

            var page = request.Page <= 0 ? 1 : request.Page;
            var pageSize = request.PageSize <= 0 ? 10 : Math.Min(request.PageSize, 200);
            var sort = string.IsNullOrWhiteSpace(request.SortBy) ? nameof(Company.Name) : request.SortBy;
            var desc = string.Equals(request.SortDir, "desc", StringComparison.OrdinalIgnoreCase);

            var ordered = (sort, desc) switch
            {
                (nameof(Company.Name), false) => q.OrderBy(c => c.Name).ThenBy(c => c.Id),
                (nameof(Company.Name), true) => q.OrderByDescending(c => c.Name).ThenByDescending(c => c.Id),
                (nameof(Company.Industry), false) => q.OrderBy(c => c.Industry).ThenBy(c => c.Id),
                (nameof(Company.Industry), true) => q.OrderByDescending(c => c.Industry).ThenByDescending(c => c.Id),
                (nameof(Company.CreatedAtUtc), false) => q.OrderBy(c => c.CreatedAtUtc).ThenBy(c => c.Id),
                (nameof(Company.CreatedAtUtc), true) => q.OrderByDescending(c => c.CreatedAtUtc).ThenByDescending(c => c.Id),
                _ => q.OrderBy(c => c.Name).ThenBy(c => c.Id)
            };

            var total = await ordered.CountAsync(ct);
            var items = await ordered
                .Skip((page - 1) * pageSize)
                .Take(pageSize)
                .Select(c => new Crm.Application.Companies.Queries.CompanyListItem(c.Id, c.Name, c.Industry, c.Address))
                .ToListAsync(ct);

            return new PagedResult<Crm.Application.Companies.Queries.CompanyListItem>(items, total, page, pageSize);
        }

        public async Task<string[]> GetDistinctIndustriesAsync(string? search = null, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            IQueryable<Company> q = db.Companies.AsNoTracking();
            if (!string.IsNullOrWhiteSpace(search))
            {
                var s = search.Trim().ToLowerInvariant();
                q = q.Where(c =>
                    c.Name.ToLower().Contains(s) ||
                    (c.Industry != null && c.Industry.ToLower().Contains(s)) ||
                    (c.Address != null && c.Address.ToLower().Contains(s))
                );
            }

            return await q.Where(c => c.Industry != null && c.Industry != "")
                .Select(c => c.Industry!)
                .Distinct()
                .OrderBy(x => x)
                .ToArrayAsync(ct);
        }

        public async Task<Company> GetByIdAsync(Guid id, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            var entity = await db.Companies.FindAsync(new object?[] { id }, ct) ?? throw new KeyNotFoundException("Company not found");
            return entity;
        }

        public async Task<Company> UpsertAsync(Company company, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            if (company.Id == Guid.Empty)
            {
                company.Id = Guid.NewGuid();
                await db.Companies.AddAsync(company, ct);
            }
            else
            {
                var existing = await db.Companies.AsTracking().FirstOrDefaultAsync(c => c.Id == company.Id, ct);
                if (existing is null)
                {
                    throw new KeyNotFoundException("Company not found");
                }

                db.Entry(existing).CurrentValues.SetValues(company);
                existing.Tags = company.Tags;
            }
            await db.SaveChangesAsync(ct);

            return company;
        }

        public async Task<int> BulkAddTagAsync(IEnumerable<Guid> ids, string tag, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            var idList = ids.Distinct().ToList();
            var companies = await db.Companies.Where(c => idList.Contains(c.Id)).ToListAsync(ct);
            foreach (var c in companies)
            {
                if (!c.Tags.Any(t => string.Equals(t, tag, StringComparison.OrdinalIgnoreCase)))
                    c.Tags.Add(tag);
            }

            await db.SaveChangesAsync(ct);

            return companies.Count;
        }

        public async Task<int> ImportCsvAsync(Stream csvStream, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            using var reader = new StreamReader(csvStream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
            _ = await reader.ReadLineAsync();
            var toAdd = new List<Company>();
            while (true)
            {
                var line = await reader.ReadLineAsync();
                if (line is null) break;
                if (string.IsNullOrWhiteSpace(line)) continue;
                var cols = line.Split(',');
                var name = cols.ElementAtOrDefault(0)?.Trim() ?? string.Empty;
                var industry = cols.ElementAtOrDefault(1)?.Trim();
                var address = cols.ElementAtOrDefault(2)?.Trim();
                var tags = (cols.ElementAtOrDefault(3)?.Split('|', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>()).Select(t => t.Trim()).ToList();
                toAdd.Add(new Company { Id = Guid.NewGuid(), Name = name, Industry = industry, Address = address, Tags = tags });
            }

            if (toAdd.Count > 0)
            {
                await db.Companies.AddRangeAsync(toAdd, ct);
                await db.SaveChangesAsync(ct);
            }

            return toAdd.Count;
        }

        public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            var entity = await db.Companies.FindAsync(new object?[] { id }, ct);
            if (entity is null)
            {
                return false;
            }

            db.Companies.Remove(entity);
            await db.SaveDeletionAsync(_storage, RelatedToType.Company, id, ct);

            return true;
        }
    }
}
