namespace Crm.Infrastructure.Jobs
{
    using Crm.Application.Common.Multitenancy;
    using Crm.Infrastructure.Seeding;
    using Microsoft.Extensions.Options;
    using Quartz;

    /// <summary>Moves the dates of the public demo to the new day and removes sessions of past visits.</summary>
    [DisallowConcurrentExecution]
    public sealed class DemoRefreshJob(IServiceProvider services, IOptions<DemoOptions> options) : IJob
    {
        public Task Execute(IJobExecutionContext context)
            => options.Value.Enabled ? PublicDemo.RefreshAsync(services, DateTime.UtcNow, context.CancellationToken) : Task.CompletedTask;
    }
}
