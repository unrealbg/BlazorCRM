namespace Crm.Web.Infrastructure;

using System.Reflection;
using Crm.Application.Common.Behaviors;
using Crm.Application.Security;
using MediatR;

/// <summary>
/// Refuses a command before it does any work. Saving checks again, also for code that sends no command.
/// </summary>
public sealed class PermissionBehavior<TReq, TRes> : IPipelineBehavior<TReq, TRes>
    where TReq : notnull
{
    private readonly IMutationAuthorizer _authorizer;

    public PermissionBehavior(IMutationAuthorizer authorizer) => _authorizer = authorizer;

    public async Task<TRes> Handle(TReq request, RequestHandlerDelegate<TRes> next, CancellationToken ct)
    {
        var permissions = request.GetType().GetCustomAttributes<RequiresPermissionAttribute>(true).Select(a => a.Policy).ToArray();
        if (permissions.Length > 0)
        {
            await _authorizer.EnsureAsync(permissions, ct);
        }

        return await next();
    }
}
