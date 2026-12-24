namespace Crm.Application.Common.Abstractions
{
    using System.Security.Claims;

    /// <summary>The signed-in user of the current HTTP request or Blazor circuit.</summary>
    public interface ICurrentPrincipal
    {
        ClaimsPrincipal? User { get; }
    }
}
