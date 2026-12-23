namespace Crm.Infrastructure.Identity
{
    using System.Security.Claims;

    using Crm.Application.Common.Abstractions;

    using Microsoft.AspNetCore.Http;

    public sealed class CurrentUser : ICurrentUser
    {
        private readonly IHttpContextAccessor _http;
        private readonly ICurrentPrincipal _principal;

        public CurrentUser(IHttpContextAccessor http, ICurrentPrincipal principal)
        {
            _http = http;
            _principal = principal;
        }

        public string? UserId => _principal.User?.FindFirstValue(ClaimTypes.NameIdentifier);

        public string? CorrelationId => _http.HttpContext?.TraceIdentifier;
    }
}
