namespace Crm.Web.Infrastructure
{
    using System.Net.Sockets;
    using System.Security.Cryptography;
    using System.Text;
    using Crm.Application.Common.Multitenancy;
    using Microsoft.Extensions.Options;

    public static class DemoAccess
    {
        /// <summary>
        /// True on the host of the public demo, when it is switched on. No other host offers entry without a password.
        /// The host decides, not the active tenant: a visitor with a workspace is still a visitor of the demo.
        /// </summary>
        public static bool IsPublicDemo(this HttpContext ctx)
            => ctx.RequestServices.GetRequiredService<IOptions<DemoOptions>>().Value.Enabled
                && ctx.Items.TryGetValue(TenantContextKeys.Context, out var host)
                && (host as TenantContext)?.TenantId == DemoTenant.Id;

        /// <summary>The address that limits apply to.</summary>
        public static string GetClientAddress(this HttpContext ctx)
        {
            var address = ctx.Connection.RemoteIpAddress;
            if (address is { IsIPv4MappedToIPv6: true })
            {
                address = address.MapToIPv4();
            }

            // One IPv6 customer usually controls a whole /64, so single addresses would not limit anything.
            return address is { AddressFamily: AddressFamily.InterNetworkV6 }
                ? Convert.ToHexString(address.GetAddressBytes(), 0, 8)
                : address?.ToString() ?? "unknown";
        }

        /// <summary>Tells visitors apart by address without storing it: only this server can compute the value.</summary>
        public static string GetClientKey(this HttpContext ctx)
        {
            var secret = ctx.RequestServices.GetRequiredService<IConfiguration>()["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is not configured.");
            return Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes($"sandbox-client:{ctx.GetClientAddress()}")));
        }
    }
}
