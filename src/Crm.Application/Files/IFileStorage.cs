namespace Crm.Application.Files
{
    public interface IFileStorage
    {
        Task<string> SaveAsync(Stream content, string fileName, string contentType, Guid tenantId, string tenantSlug, CancellationToken ct, long? maxBytes = null);

        Task<Stream> OpenReadAsync(string path, CancellationToken ct);

        Task DeleteAsync(string path, CancellationToken ct);

        /// <summary>Deletes the folder of one tenant with everything in it. A missing folder is not an error.</summary>
        Task DeleteFolderAsync(string tenantSlug, CancellationToken ct);

        /// <summary>The names of the tenant folders that exist.</summary>
        IReadOnlyList<string> GetFolders();
    }
}
