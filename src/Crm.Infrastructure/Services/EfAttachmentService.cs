namespace Crm.Infrastructure.Services
{
    using System.Collections.Concurrent;
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Services;
    using Crm.Application.Files;
    using Crm.Application.Security;
    using Crm.Domain.Entities;
    using Crm.Domain.Enums;
    using Crm.Infrastructure.Persistence;
    using Crm.Infrastructure.Sandbox;
    using Microsoft.EntityFrameworkCore;

    public class EfAttachmentService : IAttachmentService
    {
        private static readonly ConcurrentDictionary<Guid, byte> SandboxUploads = new();

        private readonly IDbContextFactory<CrmDbContext> _contexts;
        private readonly IFileStorage _storage;
        private readonly Crm.Application.Common.Multitenancy.ITenantProvider _tenant;
        private readonly IMutationAuthorizer _authorizer;

        public EfAttachmentService(IDbContextFactory<CrmDbContext> contexts, IFileStorage storage, Crm.Application.Common.Multitenancy.ITenantProvider tenant, IMutationAuthorizer authorizer)
        {
            _contexts = contexts;
            _storage = storage;
            _tenant = tenant;
            _authorizer = authorizer;
        }

        public async Task<Attachment> UploadAsync(Stream content, string fileName, string contentType, RelatedToType relatedTo, Guid? relatedId, CancellationToken ct = default)
        {
            // Before the content is stored; saving the record checks again.
            var sandbox = await _authorizer.EnsureAsync([Permissions.Attachments_Write], ct);
            if (sandbox is null)
            {
                return await StoreAsync(content, fileName, contentType, relatedTo, relatedId, null, ct);
            }

            // One upload at a time, so that a demo workspace never has more than one unfinished file on the disk.
            if (!SandboxUploads.TryAdd(sandbox.TenantId, 0))
            {
                throw new SandboxLimitException("The demo accepts one upload at a time. Wait until the current one is finished.");
            }

            try
            {
                return await StoreAsync(content, fileName, contentType, relatedTo, relatedId, sandbox.Limits, ct);
            }
            finally
            {
                SandboxUploads.TryRemove(sandbox.TenantId, out _);
            }
        }

        private async Task<Attachment> StoreAsync(Stream content, string fileName, string contentType, RelatedToType relatedTo, Guid? relatedId, SandboxOptions? limits, CancellationToken ct)
        {
            await using var db = _contexts.CreateDbContext();
            long? maxBytes = null;
            if (limits is not null)
            {
                var room = await SandboxWriteGuard.GetFileRoomAsync(db, limits, ct);
                if (room.Files <= 0 || room.Bytes <= 0)
                {
                    throw SandboxWriteGuard.FilesAreFull(limits);
                }

                maxBytes = Math.Min(limits.MaxFileBytes, room.Bytes);
            }

            var tenantSlug = await db.Tenants.AsNoTracking()
                .Where(t => t.Id == _tenant.TenantId)
                .Select(t => t.Slug)
                .FirstOrDefaultAsync(ct);

            var path = await _storage.SaveAsync(content, fileName, contentType, _tenant.TenantId, tenantSlug ?? string.Empty, ct, maxBytes);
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
            return await _storage.OpenReadAsync(entity.BlobRef ?? throw new InvalidOperationException("Attachment storage path is missing."), ct);
        }

        public async Task<bool> DeleteAsync(Guid id, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            var entity = await db.Attachments.FindAsync(new object?[] { id }, ct);
            if (entity is null)
            {
                return false;
            }

            // The file goes last: saving may be refused, and then nothing must be lost.
            db.Attachments.Remove(entity);
            await db.SaveChangesAsync(ct);
            if (!string.IsNullOrEmpty(entity.BlobRef))
            {
                await _storage.DeleteAsync(entity.BlobRef, CancellationToken.None);
            }

            return true;
        }

        public async Task<IEnumerable<Attachment>> GetForAsync(RelatedToType relatedTo, Guid relatedId, CancellationToken ct = default)
        {
            await using var db = _contexts.CreateDbContext();
            return await db.Attachments.AsNoTracking().Where(a => a.RelatedTo == relatedTo && a.RelatedId == relatedId).OrderByDescending(a => a.Id).ToListAsync(ct);
        }
    }
}
