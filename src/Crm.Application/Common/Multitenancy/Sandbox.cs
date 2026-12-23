namespace Crm.Application.Common.Multitenancy
{
    using System;

    /// <summary>
    /// Temporary workspaces of the public demo. Each visitor gets a tenant of their own that can be changed
    /// freely and is deleted when its time is up. Off unless it is switched on together with the demo.
    /// </summary>
    public sealed class SandboxOptions
    {
        public bool Enabled { get; set; }

        /// <summary>Absolute lifetime of a workspace. Activity does not extend it.</summary>
        public int LifetimeMinutes { get; set; } = 60;

        /// <summary>Workspaces that exist at the same time, including those waiting to be deleted.</summary>
        public int MaxWorkspaces { get; set; } = 20;

        public int MaxWorkspacesPerAddress { get; set; } = 5;

        /// <summary>Records of all kinds in one workspace, including the sample data.</summary>
        public int MaxRecords { get; set; } = 500;

        /// <summary>Saved changes in one workspace. Each of them also leaves a row in the audit log.</summary>
        public int MaxChanges { get; set; } = 2000;

        public int MaxFiles { get; set; } = 20;

        public long MaxFileBytes { get; set; } = 2 * 1024 * 1024;

        public long MaxTotalFileBytes { get; set; } = 10 * 1024 * 1024;

        /// <summary>Longest text in one field. Some columns have no limit of their own.</summary>
        public int MaxTextLength { get; set; } = 2000;

        public TimeSpan Lifetime => TimeSpan.FromMinutes(LifetimeMinutes);
    }

    /// <summary>Proof that the current user may change this workspace now, and how much it may hold.</summary>
    public sealed record SandboxGrant(Guid TenantId, string UserId, SandboxOptions Limits);

    /// <summary>A limit of the demo workspace was reached. The message is meant for the visitor.</summary>
    public sealed class SandboxLimitException : Exception
    {
        public SandboxLimitException(string message) : base(message)
        {
        }
    }
}
