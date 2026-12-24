namespace Crm.Infrastructure.Identity
{
    using System.Security.Claims;
    using Crm.Application.Common.Abstractions;
    using Microsoft.AspNetCore.Http;

    public sealed class CurrentPrincipal : ICurrentPrincipal
    {
        private readonly IHttpContextAccessor _http;

        public CurrentPrincipal(IHttpContextAccessor http) => _http = http;

        /// <summary>
        /// Set for the lifetime of a Blazor circuit. HttpContext must not be relied on there: it belongs to
        /// the request that opened the connection and is gone after a reconnect.
        /// </summary>
        public ClaimsPrincipal? CircuitUser { get; set; }

        public ClaimsPrincipal? User => CircuitUser ?? _http.HttpContext?.User;
    }
}
