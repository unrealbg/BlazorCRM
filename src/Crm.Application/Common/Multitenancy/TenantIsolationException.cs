namespace Crm.Application.Common.Multitenancy
{
    using System;

    /// <summary>A write was rejected because it would touch, or link to, data outside the active tenant.</summary>
    public sealed class TenantIsolationException : Exception
    {
        public TenantIsolationException(string message) : base(message) { }
    }
}
