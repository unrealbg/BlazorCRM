namespace Crm.Web.Tests.Postgres
{
    using Crm.Domain.Entities;
    using Crm.Infrastructure.Persistence;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;

    public sealed record TenantData(Tenant Tenant, Company Company, Contact Contact, Pipeline Pipeline, Stage Stage, Deal Deal, Guid AdminId);

    /// <summary>
    /// Two tenants with synthetic data in one database. alice (Admin) and amy (User) belong to alpha,
    /// bob (Admin) belongs to beta, and carol (Admin) belongs to both.
    /// </summary>
    public sealed class TwoTenants : IAsyncLifetime
    {
        public const string Alice = "alice@alpha.test";
        public const string Amy = "amy@alpha.test";
        public const string Bob = "bob@beta.test";
        public const string Carol = "carol@both.test";

        public PostgresServer Server { get; } = new();

        public PostgresApp App { get; private set; } = null!;

        public TenantData Alpha { get; private set; } = null!;

        public TenantData Beta { get; private set; } = null!;

        public async Task InitializeAsync()
        {
            await Server.InitializeAsync();
            App = new PostgresApp(await Server.NewDatabaseAsync());
            await using var scope = App.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
            var alpha = await db.Tenants.SingleAsync(t => t.Slug == "alpha");
            var beta = new Tenant { Id = Guid.NewGuid(), Slug = "beta", Name = "Beta" };
            db.Tenants.Add(beta);
            await db.SaveChangesAsync();

            await App.AddUserAsync(Amy, "User", alpha);
            await App.AddUserAsync(Bob, "Admin", beta);
            await App.AddUserAsync(Carol, "Admin", alpha, beta);

            Alpha = await SeedAsync(db, alpha, Alice);
            Beta = await SeedAsync(db, beta, Bob);
        }

        public async Task DisposeAsync()
        {
            await App.DisposeAsync();
            await Server.DisposeAsync();
        }

        private static async Task<TenantData> SeedAsync(CrmDbContext db, Tenant tenant, string adminEmail)
        {
            var company = new Company { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = $"{tenant.Name} Company", Industry = $"{tenant.Name} Industry" };
            var contact = new Contact { Id = Guid.NewGuid(), TenantId = tenant.Id, FirstName = tenant.Name, LastName = "Contact", CompanyId = company.Id };
            var pipeline = new Pipeline { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = $"{tenant.Name} Pipeline" };
            var stage = new Stage { Id = Guid.NewGuid(), TenantId = tenant.Id, Name = $"{tenant.Name} Stage", Order = 1, PipelineId = pipeline.Id };
            var deal = new Deal { Id = Guid.NewGuid(), TenantId = tenant.Id, Title = $"{tenant.Name} Deal", Currency = "EUR", StageId = stage.Id, CompanyId = company.Id };
            db.AddRange(company, contact, pipeline, stage, deal);
            await db.SaveChangesAsync();
            var admin = await db.Users.Where(u => u.Email == adminEmail).Select(u => u.Id).SingleAsync();
            return new TenantData(tenant, company, contact, pipeline, stage, deal, Guid.Parse(admin));
        }
    }
}
