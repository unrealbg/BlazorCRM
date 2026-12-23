namespace Crm.Web.Infrastructure
{
    using Crm.Application.Common.Multitenancy;
    using Microsoft.Extensions.Options;

    public static class DemoAccess
    {
        /// <summary>True on the host of the public demo, when it is switched on. No other host offers entry without a password.</summary>
        public static bool IsPublicDemo(this HttpContext ctx)
            => ctx.RequestServices.GetRequiredService<IOptions<DemoOptions>>().Value.Enabled
                && ctx.RequestServices.GetRequiredService<ITenantContextAccessor>().Current?.TenantId == DemoTenant.Id;
    }
}
