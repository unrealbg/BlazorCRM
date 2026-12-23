namespace Crm.Web.Infrastructure
{
    using System;
    using System.Security.Claims;
    using System.Threading;
    using System.Threading.Tasks;
    using Crm.Application.Common.Multitenancy;
    using Microsoft.AspNetCore.Http;
    using Microsoft.AspNetCore.OutputCaching;
    using Microsoft.Extensions.Primitives;

    /// <summary>
    /// Caches a protected GET response for one user of one tenant. The output cache runs after authorization,
    /// so ctx.User is already verified. Anonymous requests neither read nor write the cache.
    /// </summary>
    public sealed class TenantScopedOutputCachePolicy : IOutputCachePolicy
    {
        private readonly TimeSpan _duration;
        private readonly string[] _varyByQueryKeys;

        public TenantScopedOutputCachePolicy(TimeSpan duration, params string[] varyByQueryKeys)
        {
            _duration = duration;
            _varyByQueryKeys = varyByQueryKeys;
        }

        public ValueTask CacheRequestAsync(OutputCacheContext context, CancellationToken cancellationToken)
        {
            var http = context.HttpContext;
            var tenantId = http.RequestServices.GetRequiredService<ITenantContextAccessor>().Current?.TenantId;
            var userId = http.User.FindFirstValue(ClaimTypes.NameIdentifier);
            var cacheable = HttpMethods.IsGet(http.Request.Method)
                && !string.IsNullOrEmpty(userId)
                && tenantId is not null
                && http.User.GetActiveTenantId() == tenantId;

            context.EnableOutputCaching = cacheable;
            context.AllowCacheLookup = cacheable;
            context.AllowCacheStorage = cacheable;
            if (!cacheable)
            {
                return ValueTask.CompletedTask;
            }

            context.AllowLocking = true;
            context.ResponseExpirationTimeSpan = _duration;
            context.CacheVaryByRules.VaryByValues["tenant"] = tenantId!.Value.ToString("N");
            context.CacheVaryByRules.VaryByValues["user"] = userId!;
            context.CacheVaryByRules.QueryKeys = _varyByQueryKeys;
            return ValueTask.CompletedTask;
        }

        public ValueTask ServeFromCacheAsync(OutputCacheContext context, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;

        public ValueTask ServeResponseAsync(OutputCacheContext context, CancellationToken cancellationToken)
        {
            var response = context.HttpContext.Response;
            if (response.StatusCode != StatusCodes.Status200OK || !StringValues.IsNullOrEmpty(response.Headers.SetCookie))
            {
                context.AllowCacheStorage = false;
            }

            return ValueTask.CompletedTask;
        }
    }
}
