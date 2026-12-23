namespace Crm.Application.Security
{
    /// <summary>
    /// Decides whether the current user may change data now. Unlike the claims in a cookie, token or open
    /// circuit, the answer comes from the stored session, membership and roles at the time of the call.
    /// </summary>
    public interface IMutationAuthorizer
    {
        /// <exception cref="Common.Behaviors.PermissionDeniedException">The session has ended or a permission is missing.</exception>
        Task EnsureAsync(IReadOnlyCollection<string> permissions, CancellationToken ct = default);
    }
}
