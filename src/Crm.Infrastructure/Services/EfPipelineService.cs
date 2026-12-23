namespace Crm.Infrastructure.Services
{
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Services;
    using Crm.Domain.Entities;
    using Crm.Infrastructure.Persistence;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Caching.Memory;

    public class EfPipelineService : IPipelineService
    {
        private readonly IDbContextFactory<CrmDbContext> _contexts;
        private readonly IMemoryCache _cache;
        private readonly ITenantProvider _tenant;

        public EfPipelineService(IDbContextFactory<CrmDbContext> contexts, IMemoryCache cache, ITenantProvider tenant)
        {
            _contexts = contexts;
            _cache = cache;
            _tenant = tenant;
        }

        // IMemoryCache is shared by the whole process, so every key must carry the tenant.
        private string StageMapCacheKey => $"stage-map:{_tenant.TenantId:N}";

        public async Task<IEnumerable<Pipeline>> GetPipelinesAsync(Guid? tenantId = null, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            IQueryable<Pipeline> q = db.Pipelines.AsNoTracking();
            if (tenantId is Guid tid)
            {
                q = q.Where(p => p.TenantId == tid);
            }

            return await q.OrderBy(p => p.Name).ToListAsync(ct);
        }

        public async Task<IEnumerable<Stage>> GetStagesAsync(Guid pipelineId, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            return await db.Stages.AsNoTracking().Where(s => s.PipelineId == pipelineId).OrderBy(s => s.Order).ToListAsync(ct);
        }

        public async Task<Stage?> GetStageByIdAsync(Guid stageId, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            return await db.Stages.AsNoTracking().FirstOrDefaultAsync(s => s.Id == stageId, ct);
        }

        public async Task<IDictionary<Guid, string>> GetStageNameMapAsync(Guid? pipelineId = null, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            var key = pipelineId is Guid pid ? $"{StageMapCacheKey}:{pid}" : StageMapCacheKey;
            if (_cache.TryGetValue<IDictionary<Guid, string>>(key, out var cached))
            {
                if (cached is not null)
                {
                    return cached;
                }
            }

            IQueryable<Stage> q = db.Stages.AsNoTracking();
            if (pipelineId is Guid pid2)
            {
                q = q.Where(s => s.PipelineId == pid2);
            }

            var map = await q.Select(s => new { s.Id, s.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);

            _cache.Set(key, map, new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5) });
            return map;
        }

        public async Task<Pipeline> UpsertPipelineAsync(Pipeline pipeline, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            if (pipeline.Id == Guid.Empty)
            {
                pipeline.Id = Guid.NewGuid();
                await db.Pipelines.AddAsync(pipeline, ct);
            }
            else
            {
                var existing = await db.Pipelines.AsTracking().FirstOrDefaultAsync(p => p.Id == pipeline.Id, ct);
                if (existing is null)
                {
                    throw new KeyNotFoundException("Pipeline not found");
                }

                db.Entry(existing).CurrentValues.SetValues(pipeline);
            }

            await db.SaveChangesAsync(ct);
            _cache.Remove(StageMapCacheKey);
            return pipeline;
        }

        public async Task<Stage> UpsertStageAsync(Stage stage, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            if (stage.Id == Guid.Empty)
            {
                stage.Id = Guid.NewGuid();
                await db.Stages.AddAsync(stage, ct);
            }
            else
            {
                var existing = await db.Stages.AsTracking().FirstOrDefaultAsync(s => s.Id == stage.Id, ct);
                if (existing is null)
                {
                    throw new KeyNotFoundException("Stage not found");
                }

                db.Entry(existing).CurrentValues.SetValues(stage);
            }

            await db.SaveChangesAsync(ct);
            _cache.Remove(StageMapCacheKey);
            _cache.Remove($"{StageMapCacheKey}:{stage.PipelineId}");
            return stage;
        }

        public async Task<bool> DeletePipelineAsync(Guid id, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            var entity = await db.Pipelines.FindAsync(new object?[] { id }, ct);
            if (entity is null)
            {
                return false;
            }

            db.Pipelines.Remove(entity);
            await db.SaveChangesAsync(ct);
            _cache.Remove(StageMapCacheKey);
            return true;
        }

        public async Task<bool> DeleteStageAsync(Guid id, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            var entity = await db.Stages.FindAsync(new object?[] { id }, ct);
            if (entity is null)
            {
                return false;
            }

            db.Stages.Remove(entity);
            await db.SaveChangesAsync(ct);
            _cache.Remove(StageMapCacheKey);
            return true;
        }
    }
}
