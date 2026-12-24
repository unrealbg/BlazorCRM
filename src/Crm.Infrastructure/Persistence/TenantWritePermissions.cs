namespace Crm.Infrastructure.Persistence
{
    using Crm.Application.Common.Behaviors;
    using Crm.Application.Security;
    using Crm.Domain.Common;
    using Crm.Domain.Entities;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.ChangeTracking;

    /// <summary>
    /// The permissions that the pending changes of a context need. Every write of tenant data is saved through
    /// CrmDbContext, so pages, commands, API endpoints and imports cannot miss the check.
    /// </summary>
    internal static class TenantWritePermissions
    {
        public static IReadOnlyCollection<string> For(ChangeTracker changes)
        {
            var required = new HashSet<string>(StringComparer.Ordinal);
            foreach (var entry in changes.Entries<ITenantOwned>().Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted))
            {
                required.UnionWith(For(entry));
            }

            return required;
        }

        private static IEnumerable<string> For(EntityEntry entry) => entry.Entity switch
        {
            Company => [Permissions.Companies_Write],
            Contact => [Permissions.Contacts_Write],
            Deal => ForDeal(entry),
            Activity => [Permissions.Activities_Write],
            TaskItem => [Permissions.Tasks_Write],
            Attachment => [Permissions.Attachments_Write],
            Pipeline or Stage => [Permissions.Pipelines_Write],

            // A new kind of tenant data stays read-only until someone decides who may change it.
            _ => throw new PermissionDeniedException($"{entry.Metadata.ClrType.Name} (no permission defined)", isAuthenticated: true)
        };

        private static IEnumerable<string> ForDeal(EntityEntry entry)
        {
            if (entry.State != EntityState.Modified)
            {
                return [Permissions.Deals_Write];
            }

            var changed = entry.Properties.Where(p => p.IsModified).Select(p => p.Metadata.Name).ToHashSet();
            var moved = changed.Remove(nameof(Deal.StageId));
            return (moved, changed.Count > 0) switch
            {
                (true, false) => [Permissions.Deals_Move],
                (true, true) => [Permissions.Deals_Move, Permissions.Deals_Write],
                _ => [Permissions.Deals_Write]
            };
        }
    }
}
