namespace Crm.Application.Common.Multitenancy
{
    using System;

    /// <summary>
    /// The public demo. Its tenant has a fixed identifier, so the rule that nobody may change its data does
    /// not depend on configuration, roles or accounts.
    /// </summary>
    public static class DemoTenant
    {
        public static readonly Guid Id = new("d3300000-0000-4000-8000-000000000001");

        /// <summary>The account behind every visitor. It has no password; each visitor gets a separate session.</summary>
        public static readonly Guid VisitorId = new("d3300000-0000-4000-8000-000000000002");

        /// <summary>How long one visit may last.</summary>
        public static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(8);
    }

    public sealed class DemoOptions
    {
        public const string Section = "Demo";

        /// <summary>Offers the demo to anonymous visitors on the host of its tenant.</summary>
        public bool Enabled { get; set; }

        public string TenantSlug { get; set; } = "showcase";

        public SandboxOptions Sandbox { get; set; } = new();

        /// <summary>Workspaces are part of the public demo, so they never exist without it.</summary>
        public bool OffersSandbox => Enabled && Sandbox.Enabled;
    }
}
