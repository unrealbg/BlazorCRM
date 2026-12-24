namespace Crm.Infrastructure.Jobs
{
    using Crm.Application.Common.Multitenancy;
    using Crm.Infrastructure.Sandbox;
    using Microsoft.Extensions.Options;
    using Quartz;

    /// <summary>Deletes demo workspaces whose time is up.</summary>
    [DisallowConcurrentExecution]
    public sealed class SandboxCleanupJob(SandboxWorkspaceService workspaces, IOptions<DemoOptions> options) : IJob
    {
        public Task Execute(IJobExecutionContext context)
            => options.Value.OffersSandbox ? workspaces.CleanUpAsync(everything: false, context.CancellationToken) : Task.CompletedTask;
    }
}
