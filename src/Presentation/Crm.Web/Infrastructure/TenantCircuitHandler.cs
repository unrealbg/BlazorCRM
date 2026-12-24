namespace Crm.Web.Infrastructure
{
    using System.Security.Claims;
    using Crm.Application.Common.Multitenancy;
    using Crm.Infrastructure.Identity;
    using Microsoft.AspNetCore.Components.Authorization;
    using Microsoft.AspNetCore.Components.Server.Circuits;

    /// <summary>Gives a circuit's scoped services its user and tenant, and withdraws them when the session ends.</summary>
    public sealed class TenantCircuitHandler : CircuitHandler, IDisposable
    {
        private readonly AuthenticationStateProvider _authentication;
        private readonly ITenantContextAccessor _tenant;
        private readonly CurrentPrincipal _principal;

        public TenantCircuitHandler(AuthenticationStateProvider authentication, ITenantContextAccessor tenant, CurrentPrincipal principal)
        {
            _authentication = authentication;
            _tenant = tenant;
            _principal = principal;
        }

        // Before any other handler and before the components render.
        public override int Order => int.MinValue;

        public override async Task OnCircuitOpenedAsync(Circuit circuit, CancellationToken cancellationToken)
        {
            Apply((await _authentication.GetAuthenticationStateAsync()).User);
            _authentication.AuthenticationStateChanged += OnAuthenticationStateChanged;
        }

        private async void OnAuthenticationStateChanged(Task<AuthenticationState> state)
        {
            try
            {
                Apply((await state).User);
            }
            catch
            {
                Apply(new ClaimsPrincipal(new ClaimsIdentity()));
            }
        }

        private void Apply(ClaimsPrincipal user)
        {
            _principal.CircuitUser = user;
            _tenant.Current = user.GetActiveTenantId() is Guid tenantId
                ? new TenantContext(tenantId, user.FindFirstValue(TenantClaims.TenantSlug) ?? string.Empty, user.FindFirstValue(TenantClaims.TenantName) ?? string.Empty)
                : null;
        }

        public void Dispose() => _authentication.AuthenticationStateChanged -= OnAuthenticationStateChanged;
    }
}
