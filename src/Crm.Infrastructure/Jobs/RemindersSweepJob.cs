namespace Crm.Infrastructure.Jobs
{
    using Crm.Application.Notifications;
    using Crm.Application.Common.Multitenancy;
    using Crm.Domain.Enums;
    using Crm.Infrastructure.Persistence;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.Logging;
    using Quartz;

    [DisallowConcurrentExecution]
    public sealed class RemindersSweepJob : IJob
    {
        private readonly ILogger<RemindersSweepJob> _logger;
        private readonly IServiceProvider _sp;

        public RemindersSweepJob(ILogger<RemindersSweepJob> logger, IServiceProvider sp)
        {
            _logger = logger;
            _sp = sp;
        }

        public async Task Execute(IJobExecutionContext context)
        {
            using var scope = _sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
            var notifier = scope.ServiceProvider.GetRequiredService<INotificationService>();
            var tenantAccessor = scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>();

            var now = DateTime.UtcNow;
            var soon = now.AddMinutes(15);

            // Visitors of the public demo share its account, so they must not share an inbox.
            var tenants = await db.Tenants.AsNoTracking()
                .Where(t => t.Id != DemoTenant.Id)
                .Select(t => new { t.Id, t.Slug, t.Name, IsWorkspace = db.SandboxWorkspaces.Any(w => w.TenantId == t.Id) })
                .ToListAsync();

            try
            {
                foreach (var tenant in tenants)
                {
                    tenantAccessor.Current = new TenantContext(tenant.Id, tenant.Slug, tenant.Name);

                    var dueActivities = await db.Activities.AsNoTracking()
                                            .Where(a => a.DueAt != null && a.Status != ActivityStatus.Completed && a.DueAt <= soon)
                                            .OrderBy(a => a.DueAt)
                                            .Take(50)
                                            .ToListAsync();

                    foreach (var a in dueActivities)
                    {
                        var msg = $"Activity {a.Type} due at {a.DueAt:yyyy-MM-dd HH:mm} (Status: {a.Status})";
                        await RemindAsync(tenant.Id, tenant.IsWorkspace, a.OwnerId, a.Id, a.DueAt!.Value, "Activity", msg);
                        _logger.LogInformation("Reminder published for activity {ActivityId} in tenant {TenantId}.", a.Id, tenant.Id);
                    }

                    var dueTasks = await db.Tasks.AsNoTracking()
                                       .Where(t => t.DueAt != null && t.Status != TaskStatus.Done && t.DueAt <= soon)
                                       .OrderBy(t => t.DueAt)
                                       .Take(50)
                                       .ToListAsync();

                    foreach (var t in dueTasks)
                    {
                        var msg = $"Task '{t.Title}' due {t.DueAt:yyyy-MM-dd HH:mm} (Priority: {t.Priority})";
                        await RemindAsync(tenant.Id, tenant.IsWorkspace, t.OwnerId, t.Id, t.DueAt!.Value, "Task", msg);
                        _logger.LogInformation("Reminder published for task {TaskId} in tenant {TenantId}.", t.Id, tenant.Id);
                    }

                    if (tenant.IsWorkspace && !await db.SandboxWorkspaces.AnyAsync(w => w.TenantId == tenant.Id && w.EndedAtUtc == null))
                    {
                        // It was deleted in the meantime, and nobody would remove these reminders later.
                        notifier.Forget(tenant.Id);
                    }
                }
            }
            finally
            {
                tenantAccessor.Current = null;
            }

            // A demo visit is short: there every reminder comes once, and again only when the record is overdue.
            Task RemindAsync(Guid tenantId, bool once, Guid? ownerId, Guid recordId, DateTime dueAt, string title, string message)
            {
                var severity = dueAt < now ? "Error" : "Warning";
                return once
                    ? notifier.PublishOnceAsync(tenantId, ownerId?.ToString(), $"{recordId}:{dueAt:O}:{severity}", title, message, severity)
                    : notifier.PublishAsync(tenantId, ownerId?.ToString(), title, message, severity);
            }
        }
    }
}
