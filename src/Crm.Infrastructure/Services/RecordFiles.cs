namespace Crm.Infrastructure.Services
{
    using Crm.Application.Files;
    using Crm.Domain.Enums;
    using Crm.Infrastructure.Persistence;
    using Microsoft.EntityFrameworkCore;

    /// <summary>Files cannot be reached without their record, so they are deleted together with it.</summary>
    internal static class RecordFiles
    {
        /// <summary>
        /// Saves the pending deletion of a record and of its files at once. The stored content goes last: saving may be
        /// refused, and then nothing must be lost.
        /// </summary>
        public static async Task SaveDeletionAsync(this CrmDbContext db, IFileStorage storage, RelatedToType relatedTo, Guid relatedId, CancellationToken ct)
        {
            var files = await db.Attachments.Where(a => a.RelatedTo == relatedTo && a.RelatedId == relatedId).ToListAsync(ct);
            db.Attachments.RemoveRange(files);
            await db.SaveChangesAsync(ct);
            foreach (var path in files.Select(f => f.BlobRef).Where(p => !string.IsNullOrEmpty(p)))
            {
                await storage.DeleteAsync(path!, CancellationToken.None);
            }
        }
    }
}
