namespace Crm.Infrastructure.Services
{
    using Crm.Application.Services;
    using Crm.Application.Files;
    using Crm.Domain.Entities;
    using Crm.Domain.Enums;
    using Crm.Infrastructure.Persistence;
    using Microsoft.EntityFrameworkCore;

    public class EfAttachmentService : IAttachmentService
    {
        private readonly IDbContextFactory<CrmDbContext> _contexts;
        private readonly IFileStorage _storage;
        private readonly Crm.Application.Common.Multitenancy.ITenantProvider _tenant;

        public EfAttachmentService(IDbContextFactory<CrmDbContext> contexts, IFileStorage storage, Crm.Application.Common.Multitenancy.ITenantProvider tenant)
        {
            _contexts = contexts;
            _storage = storage;
            _tenant = tenant;
        }

        public async Task<Attachment> UploadAsync(Stream content, string fileName, string contentType, RelatedToType relatedTo, Guid? relatedId, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            var tenantSlug = await db.Tenants.AsNoTracking()
                .Where(t => t.Id == _tenant.TenantId)
                .Select(t => t.Slug)
                .FirstOrDefaultAsync(ct);

            var path = await _storage.SaveAsync(content, fileName, contentType, _tenant.TenantId, tenantSlug ?? string.Empty, ct);
            long size;
            await using (var saved = await _storage.OpenReadAsync(path, ct))
            {
                size = saved.Length; // a browser upload stream does not know its position or allow seeking
            }

            var entity = new Attachment { Id = Guid.NewGuid(), FileName = fileName, Size = size, BlobRef = path, ContentType = contentType, RelatedTo = relatedTo, RelatedId = relatedId, TenantId = _tenant.TenantId };
            await db.Attachments.AddAsync(entity, ct);
            try
            {
                await db.SaveChangesAsync(ct);
            }
            catch
            {
                // For example: the related record is not in this tenant. Do not leave an orphaned file behind.
                await _storage.DeleteAsync(path, CancellationToken.None);
                throw;
            }

            return entity;
        }

        public async Task<Stream> OpenReadAsync(Guid id, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            var entity = await db.Attachments.FirstAsync(a => a.Id == id, ct);
            await NormalizeBlobRefAsync(db, entity, ct);
            return await _storage.OpenReadAsync(entity.BlobRef!, ct);
        }

        public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            var entity = await db.Attachments.FindAsync(new object?[] { id }, ct);
            if (entity is null)
            {
                return false;
            }

            if (!string.IsNullOrEmpty(entity.BlobRef))
            {
                await NormalizeBlobRefAsync(db, entity, ct);
                await _storage.DeleteAsync(entity.BlobRef, ct);
            }

            db.Attachments.Remove(entity);
            await db.SaveChangesAsync(ct);
            return true;
        }

        public async Task<IEnumerable<Attachment>> GetForAsync(RelatedToType relatedTo, Guid relatedId, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            return await db.Attachments.AsNoTracking().Where(a => a.RelatedTo == relatedTo && a.RelatedId == relatedId).OrderByDescending(a => a.Id).ToListAsync(ct);
        }

        private async Task NormalizeBlobRefAsync(CrmDbContext db, Attachment entity, CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(entity.BlobRef))
            {
                throw new InvalidOperationException("Attachment storage path is missing.");
            }

            if (_storage is not Crm.Infrastructure.Files.LocalFileStorage local)
            {
                return;
            }

            if (local.NormalizeExistingPath(entity.BlobRef, out var relative))
            {
                entity.BlobRef = relative;
                await db.SaveChangesAsync(ct);
            }
        }
    }
}
