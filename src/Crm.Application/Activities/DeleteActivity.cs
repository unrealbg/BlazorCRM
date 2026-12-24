namespace Crm.Application.Activities
{
    using FluentValidation;
    using MediatR;
    using Crm.Application.Services;
    using Crm.Application.Security;
    using Crm.Application.Common.Behaviors;

    [RequiresPermission(Permissions.Activities_Write)]
    public sealed record DeleteActivity(Guid Id) : IRequest<bool>;

    public sealed class DeleteActivityValidator : AbstractValidator<DeleteActivity>
    {
        public DeleteActivityValidator() { RuleFor(x => x.Id).NotEmpty(); }
    }

    public sealed class DeleteActivityHandler : IRequestHandler<DeleteActivity, bool>
    {
        private readonly IActivityService _svc;
        public DeleteActivityHandler(IActivityService svc) => _svc = svc;

        public Task<bool> Handle(DeleteActivity r, CancellationToken ct) => _svc.DeleteAsync(r.Id, ct);
    }
}
