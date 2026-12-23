namespace Crm.Infrastructure.Persistence
{
    using System;
    using System.Collections.Generic;
    using System.Linq;
    using System.Threading;
    using System.Threading.Tasks;
    using Crm.Application.Common.Multitenancy;
    using Crm.Domain.Common;
    using Crm.Domain.Entities;
    using Crm.Domain.Enums;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.ChangeTracking;

    /// <summary>
    /// Enforces tenant ownership on every write. Query filters only protect reads: the model has no foreign
    /// keys between tenant entities, so a request could otherwise store a link to another tenant's record.
    /// </summary>
    internal static class TenantWriteGuard
    {
        private sealed record Reference(Type Target, Guid Id, Guid TenantId, string Description);

        public static async Task EnforceAsync(CrmDbContext db, Guid? currentTenantId, CancellationToken ct)
        {
            var entries = db.ChangeTracker.Entries<ITenantOwned>()
                .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                .ToList();
            if (entries.Count == 0)
            {
                return;
            }

            // Only a system context gets here without an active tenant. It must name the tenant explicitly.
            Guid? activeTenant = currentTenantId is Guid id && id != Guid.Empty ? id : null;
            foreach (var entry in entries)
            {
                EnforceOwnership(entry, activeTenant);
            }

            await EnforceReferencesAsync(db, entries, ct);
        }

        private static void EnforceOwnership(EntityEntry<ITenantOwned> entry, Guid? activeTenant)
        {
            var tenantId = entry.Property(e => e.TenantId);
            var name = entry.Metadata.ClrType.Name;

            if (entry.State == EntityState.Added)
            {
                if (tenantId.CurrentValue == Guid.Empty)
                {
                    tenantId.CurrentValue = activeTenant
                        ?? throw new TenantIsolationException($"{name} cannot be created without a tenant.");
                }
            }
            else
            {
                if (tenantId.CurrentValue == Guid.Empty)
                {
                    // An update that did not mention the tenant must not detach the record from it.
                    tenantId.CurrentValue = tenantId.OriginalValue;
                }

                if (tenantId.CurrentValue != tenantId.OriginalValue)
                {
                    throw new TenantIsolationException($"{name} cannot be moved to another tenant.");
                }
            }

            if (activeTenant is not null && tenantId.CurrentValue != activeTenant)
            {
                throw new TenantIsolationException($"{name} belongs to another tenant.");
            }
        }

        private static async Task EnforceReferencesAsync(CrmDbContext db, List<EntityEntry<ITenantOwned>> entries, CancellationToken ct)
        {
            var references = entries.Where(e => e.State != EntityState.Deleted).SelectMany(GetChangedReferences).ToList();
            foreach (var group in references.GroupBy(r => (r.Target, r.TenantId)))
            {
                var (target, tenantId) = group.Key;
                var ids = group.Select(r => r.Id).ToHashSet();
                ids.ExceptWith(PendingIds(db, target, tenantId));
                if (ids.Count == 0)
                {
                    continue;
                }

                ids.ExceptWith(await ExistingIdsAsync(db, target, tenantId, ids.ToArray(), ct));
                if (ids.Count > 0)
                {
                    var missing = group.First(r => ids.Contains(r.Id));
                    throw new TenantIsolationException($"{missing.Description} does not refer to a record of this tenant.");
                }
            }
        }

        private static IEnumerable<Reference> GetChangedReferences(EntityEntry<ITenantOwned> entry)
        {
            var tenantId = entry.Entity.TenantId;
            var name = entry.Metadata.ClrType.Name;

            bool Changed(params string[] properties)
                => entry.State == EntityState.Added
                    || properties.Any(p => !Equals(entry.Property(p).CurrentValue, entry.Property(p).OriginalValue));

            Reference? To<TTarget>(string property)
                => Changed(property) && entry.Property(property).CurrentValue is Guid id
                    ? new Reference(typeof(TTarget), id, tenantId, $"{name}.{property}")
                    : null;

            Reference? ToRelated(RelatedToType relatedTo, Guid? relatedId)
            {
                if (relatedId is not Guid id || !Changed(nameof(Activity.RelatedTo), nameof(Activity.RelatedId)))
                {
                    return null;
                }

                var target = relatedTo switch
                {
                    RelatedToType.Company => typeof(Company),
                    RelatedToType.Contact => typeof(Contact),
                    RelatedToType.Deal => typeof(Deal),
                    _ => throw new TenantIsolationException($"{name}.RelatedId needs a related record type.")
                };
                return new Reference(target, id, tenantId, $"{name}.RelatedId");
            }

            var references = entry.Entity switch
            {
                Contact => new[] { To<Company>(nameof(Contact.CompanyId)) },
                Stage => new[] { To<Pipeline>(nameof(Stage.PipelineId)) },
                Deal => new[]
                {
                    To<Stage>(nameof(Deal.StageId)),
                    To<Company>(nameof(Deal.CompanyId)),
                    To<Contact>(nameof(Deal.ContactId)),
                    To<TenantUser>(nameof(Deal.OwnerId))
                },
                Activity a => new[] { ToRelated(a.RelatedTo, a.RelatedId), To<TenantUser>(nameof(Activity.OwnerId)) },
                TaskItem t => new[] { ToRelated(t.RelatedTo, t.RelatedId), To<TenantUser>(nameof(TaskItem.OwnerId)) },
                Attachment f => new[] { ToRelated(f.RelatedTo, f.RelatedId) },
                _ => Array.Empty<Reference?>()
            };
            return references.OfType<Reference>();
        }

        /// <summary>Records that are being created in the same save.</summary>
        private static IEnumerable<Guid> PendingIds(CrmDbContext db, Type target, Guid tenantId)
            => db.ChangeTracker.Entries<ITenantOwned>()
                .Where(e => e.State == EntityState.Added && e.Entity.GetType() == target && e.Entity.TenantId == tenantId)
                .Select(e => ((BaseEntity)e.Entity).Id);

        private static async Task<IEnumerable<Guid>> ExistingIdsAsync(CrmDbContext db, Type target, Guid tenantId, Guid[] ids, CancellationToken ct)
        {
            if (target == typeof(TenantUser))
            {
                var userIds = ids.Select(i => i.ToString()).ToArray();
                var tenant = tenantId.ToString();
                var members = await db.UserClaims.AsNoTracking()
                    .Where(c => c.ClaimType == TenantClaims.TenantId && c.ClaimValue == tenant && userIds.Contains(c.UserId))
                    .Select(c => c.UserId)
                    .ToListAsync(ct);
                return members.Select(Guid.Parse);
            }

            if (target == typeof(Company)) return await Query<Company>();
            if (target == typeof(Contact)) return await Query<Contact>();
            if (target == typeof(Deal)) return await Query<Deal>();
            if (target == typeof(Stage)) return await Query<Stage>();
            if (target == typeof(Pipeline)) return await Query<Pipeline>();
            throw new InvalidOperationException($"No tenant lookup for {target.Name}.");

            // The tenant is matched explicitly, because there may be no active tenant for the query filter.
            async Task<IEnumerable<Guid>> Query<T>() where T : BaseEntity, ITenantOwned
                => await db.Set<T>().IgnoreQueryFilters().AsNoTracking()
                    .Where(e => e.TenantId == tenantId && ids.Contains(e.Id))
                    .Select(e => e.Id)
                    .ToListAsync(ct);
        }
    }
}
