namespace Crm.Infrastructure.Sandbox
{
    using Crm.Application.Common.Behaviors;
    using Crm.Application.Common.Multitenancy;
    using Crm.Domain.Common;
    using Crm.Domain.Entities;
    using Crm.Infrastructure.Persistence;
    using Microsoft.EntityFrameworkCore;

    /// <summary>Locks the workspace for the transaction of the caller, checks that it is still open, and applies its limits.</summary>
    internal static class SandboxWriteGuard
    {
        /// <summary>More waiting changes than this are not from a person who uses the pages.</summary>
        private const int MaxWaitingChanges = 8;

        private static readonly TimeSpan MaxWait = TimeSpan.FromSeconds(15);

        private static readonly Dictionary<Guid, Queue> Queues = [];

        /// <summary>
        /// Changes of one workspace are saved one after another. They wait here, before they take a database connection:
        /// otherwise a visitor with a few workspaces could keep the connections of all others. Dispose the result to let
        /// the next one in.
        /// </summary>
        /// <param name="hasTransaction">The caller holds a connection, and perhaps the lock of the workspace, already. Waiting for others would then block them and itself.</param>
        public static async Task<IDisposable> EnterAsync(Guid tenantId, bool hasTransaction, CancellationToken ct)
        {
            Queue? queue;
            lock (Queues)
            {
                if (!Queues.TryGetValue(tenantId, out queue))
                {
                    Queues[tenantId] = queue = new Queue(tenantId);
                }

                if (queue.Length >= MaxWaitingChanges)
                {
                    throw Busy();
                }

                queue.Length++;
            }

            try
            {
                if (hasTransaction)
                {
                    return new Place(queue, hasTurn: false);
                }

                return await queue.Turn.WaitAsync(MaxWait, ct) ? new Place(queue, hasTurn: true) : throw Busy();
            }
            catch
            {
                Leave(queue);
                throw;
            }
        }

        private static SandboxLimitException Busy() => new("Too many changes at the same time. Wait a moment and try again.");

        private static void Leave(Queue queue)
        {
            lock (Queues)
            {
                if (--queue.Length == 0)
                {
                    Queues.Remove(queue.TenantId);
                }
            }
        }

        public static async Task EnforceAsync(CrmDbContext db, SandboxGrant grant, CancellationToken ct)
        {
            var locked = await db.SandboxWorkspaces
                .FromSql($"""SELECT * FROM "SandboxWorkspaces" WHERE "TenantId" = {grant.TenantId} FOR UPDATE""")
                .AsTracking()
                .ToListAsync(ct);
            if (locked.SingleOrDefault() is not { } workspace)
            {
                throw new PermissionDeniedException("workspace", isAuthenticated: false);
            }

            // An earlier save of the same context may have loaded the row; only the locked values count.
            await db.Entry(workspace).ReloadAsync(ct);
            if (!workspace.IsOpenTo(grant.UserId, DateTime.UtcNow))
            {
                throw new PermissionDeniedException("workspace", isAuthenticated: false);
            }

            var entries = db.ChangeTracker.Entries<ITenantOwned>()
                .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
                .ToList();
            var limits = grant.Limits;

            workspace.ChangeCount += entries.Count;
            if (workspace.ChangeCount > limits.MaxChanges)
            {
                throw new SandboxLimitException($"This demo workspace has reached its limit of {limits.MaxChanges} changes. Start a new one to continue.");
            }

            var texts = entries.Where(e => e.State != EntityState.Deleted)
                .SelectMany(e => e.Properties)
                .Select(p => p.CurrentValue switch { string s => s.Length, List<string> list => list.Sum(s => s.Length + 1), _ => 0 });
            if (texts.Any(length => length > limits.MaxTextLength))
            {
                throw new SandboxLimitException($"The demo accepts up to {limits.MaxTextLength} characters in one field.");
            }

            // Deleting is always possible, also in a full workspace.
            var growth = entries.Count(e => e.State == EntityState.Added) - entries.Count(e => e.State == EntityState.Deleted);
            if (growth > 0 && await CountRecordsAsync(db, ct) + growth > limits.MaxRecords)
            {
                throw new SandboxLimitException($"This demo workspace is limited to {limits.MaxRecords} records. Delete some, or start a new workspace.");
            }

            var files = entries.Where(e => e.Entity is Attachment && e.State == EntityState.Added).Select(e => (Attachment)e.Entity).ToList();
            if (files.Count > 0)
            {
                var room = await GetFileRoomAsync(db, limits, ct);
                if (files.Count > room.Files || files.Sum(f => f.Size) > room.Bytes)
                {
                    throw FilesAreFull(limits);
                }
            }
        }

        /// <summary>How many more files the workspace of this context may hold, and how large they may be together.</summary>
        public static async Task<(int Files, long Bytes)> GetFileRoomAsync(CrmDbContext db, SandboxOptions limits, CancellationToken ct)
        {
            var sizes = await db.Attachments.AsNoTracking().Select(a => a.Size).ToListAsync(ct);
            return (limits.MaxFiles - sizes.Count, limits.MaxTotalFileBytes - sizes.Sum());
        }

        public static SandboxLimitException FilesAreFull(SandboxOptions limits)
            => new($"This demo workspace is limited to {limits.MaxFiles} files and {limits.MaxTotalFileBytes / 1024 / 1024} MB in total. Delete some files first.");

        private static Task<int> CountRecordsAsync(CrmDbContext db, CancellationToken ct)
            => db.Companies.Select(e => e.Id)
                .Concat(db.Contacts.Select(e => e.Id))
                .Concat(db.Pipelines.Select(e => e.Id))
                .Concat(db.Stages.Select(e => e.Id))
                .Concat(db.Deals.Select(e => e.Id))
                .Concat(db.Activities.Select(e => e.Id))
                .Concat(db.Tasks.Select(e => e.Id))
                .Concat(db.Attachments.Select(e => e.Id))
                .CountAsync(ct);

        private sealed class Queue(Guid tenantId)
        {
            public Guid TenantId { get; } = tenantId;

            public SemaphoreSlim Turn { get; } = new(1, 1);

            /// <summary>The change that is being saved and those that wait for it.</summary>
            public int Length { get; set; }
        }

        private sealed class Place(Queue queue, bool hasTurn) : IDisposable
        {
            public void Dispose()
            {
                if (hasTurn)
                {
                    queue.Turn.Release();
                }

                Leave(queue);
            }
        }
    }
}
