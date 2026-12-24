namespace Crm.Web.Components
{
    using Crm.Application.Companies;
    using Crm.Application.Contacts;
    using Crm.Application.Deals;
    using Crm.Application.Services;
    using Crm.Domain.Entities;

    using MediatR;

    using Microsoft.AspNetCore.Components;
    using Microsoft.JSInterop;

    public partial class QuickCreateModal
    {
        [Inject]
        IJSRuntime JS { get; set; } = default!;

        [Inject]
        IMediator Mediator { get; set; } = default!;

        [Inject]
        IPipelineService Pipelines { get; set; } = default!;

        [Inject]
        NavigationManager Nav { get; set; } = default!;

        private List<Stage> _stages = [];
        private bool _busy;

        public string Type { get; set; } = "Company";

        /// <summary>The name of a company or the title of a deal.</summary>
        public string Title { get; set; } = string.Empty;

        public string FirstName { get; set; } = string.Empty;

        public string LastName { get; set; } = string.Empty;

        public string? Email { get; set; }

        public decimal Amount { get; set; }

        public string Currency { get; set; } = "USD";

        public Guid StageId { get; set; }

        private Task Hide() => JS.InvokeVoidAsync("closeModal", "modalQuickCreate").AsTask();

        private async Task ChangeTypeAsync(ChangeEventArgs e)
        {
            Type = e.Value?.ToString() ?? "Company";
            if (Type == "Deal")
            {
                var pipeline = (await Pipelines.GetPipelinesAsync()).FirstOrDefault();
                _stages = pipeline is null ? [] : (await Pipelines.GetStagesAsync(pipeline.Id)).OrderBy(s => s.Order).ToList();
                StageId = _stages.FirstOrDefault()?.Id ?? Guid.Empty;
            }
        }

        private async Task Create()
        {
            if (_busy)
            {
                return;
            }

            _busy = true;
            try
            {
                var page = Type switch
                {
                    "Contact" => $"/contacts/{await Mediator.Send(new CreateContact(FirstName.Trim(), LastName.Trim(), string.IsNullOrWhiteSpace(Email) ? null : Email.Trim(), null, null, null, null))}",
                    "Deal" when StageId == Guid.Empty => throw new InvalidOperationException("A deal needs a pipeline with at least one stage."),
                    "Deal" => $"/deals/{await Mediator.Send(new CreateDeal(Title.Trim(), Amount, Currency.Trim().ToUpperInvariant(), 10, StageId, null, null, null, null))}",
                    _ => $"/companies/{await Mediator.Send(new CreateCompany(Title.Trim(), null, null))}"
                };

                (Title, FirstName, LastName, Email, Amount) = (string.Empty, string.Empty, string.Empty, null, 0);
                await Hide();
                await JS.InvokeVoidAsync("showToast", $"{Type} created");
                Nav.NavigateTo(page);
            }
            catch (Exception ex)
            {
                await JS.InvokeVoidAsync("showToast", ex.Message, "error");
            }
            finally
            {
                _busy = false;
            }
        }
    }
}
