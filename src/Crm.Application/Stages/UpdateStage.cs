namespace Crm.Application.Stages
{
    using FluentValidation;
    using MediatR;
    using Crm.Application.Services;
    using Crm.Application.Security;
    using Crm.Application.Common.Behaviors;

    [RequiresPermission(Permissions.Pipelines_Write)]
    public sealed record UpdateStage(Guid Id, string Name, int Order) : IRequest<bool>;

    public sealed class UpdateStageValidator : AbstractValidator<UpdateStage>
    {
        public UpdateStageValidator()
        {
            RuleFor(x => x.Id).NotEmpty();
            RuleFor(x => x.Name).NotEmpty().MaximumLength(100);
        }
    }

    public sealed class UpdateStageHandler : IRequestHandler<UpdateStage, bool>
    {
        private readonly IPipelineService _svc;
        public UpdateStageHandler(IPipelineService svc) => _svc = svc;

        public async Task<bool> Handle(UpdateStage r, CancellationToken ct)
        {
            var current = await _svc.GetStageByIdAsync(r.Id, ct) ?? throw new KeyNotFoundException("Stage not found");
            current.Name = r.Name;
            current.Order = r.Order;
            await _svc.UpsertStageAsync(current, ct);
            return true;
        }
    }
}
