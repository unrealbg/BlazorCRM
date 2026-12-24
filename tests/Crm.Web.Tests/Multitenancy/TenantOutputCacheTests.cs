namespace Crm.Web.Tests.Multitenancy
{
    using System.Linq;
    using System.Net;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using Crm.Domain.Entities;
    using Crm.Infrastructure.Persistence;
    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Mvc.Testing;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.EntityFrameworkCore.Storage;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using Microsoft.Extensions.DependencyInjection.Extensions;

    public class TenantOutputCacheTests
    {
        private sealed class TestWebApplicationFactory : WebApplicationFactory<Program>
        {
            public Guid Tenant1Id { get; } = Guid.Parse("11111111-1111-1111-1111-111111111111");
            public Guid Tenant2Id { get; } = Guid.Parse("22222222-2222-2222-2222-222222222222");
            private static readonly InMemoryDatabaseRoot DbRoot = new();
            private readonly string _dbName = $"crm-test-{Guid.NewGuid()}";

            protected override void ConfigureWebHost(IWebHostBuilder builder)
            {
                builder.UseEnvironment("Testing");

                builder.ConfigureAppConfiguration(cfg =>
                {
                    var settings = new Dictionary<string, string?>
                    {
                        ["Tenancy:DefaultTenantSlug"] = "demo",
                        ["Tenancy:DefaultTenantName"] = "Demo",
                        ["Tenancy:BaseDomain"] = "crm.yourdomain.com",
                        ["Tenancy:DevHostSuffix"] = "localhost",
                        ["Jwt:Key"] = "TEST_KEY_01234567890123456789012345678901",
                        ["Jwt:Issuer"] = "BlazorCrm",
                        ["Jwt:Audience"] = "BlazorCrmClients"
                    };

                    cfg.AddInMemoryCollection(settings);
                });

                builder.ConfigureServices(services =>
                {
                    services.RemoveAll<DbContextOptions<CrmDbContext>>();
                    services.AddDbContext<CrmDbContext>(o => o.UseInMemoryDatabase(_dbName, DbRoot));
                });
            }
        }

        private static async Task SeedAsync(IServiceProvider services, Guid tenant1Id, Guid tenant2Id)
        {
            using var scope = services.CreateScope();
            await using var db = scope.ServiceProvider.SystemDb();
            await db.Database.EnsureCreatedAsync();

            db.Tenants.Add(new Tenant { Id = tenant1Id, Name = "Demo", Slug = "demo" });
            db.Tenants.Add(new Tenant { Id = tenant2Id, Name = "Tenant 2", Slug = "tenant2" });

            db.Companies.Add(new Company { Id = Guid.NewGuid(), Name = "Tenant1Co", TenantId = tenant1Id });
            db.Companies.Add(new Company { Id = Guid.NewGuid(), Name = "Tenant2Co", TenantId = tenant2Id });
            await db.SaveChangesAsync();

            var userManager = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser>>();
            await EnsureUserAsync(userManager, "admin1@local", tenant1Id, "demo");
            await EnsureUserAsync(userManager, "admin2@local", tenant2Id, "tenant2");
        }

        private static async Task EnsureUserAsync(Microsoft.AspNetCore.Identity.UserManager<Microsoft.AspNetCore.Identity.IdentityUser> userManager, string email, Guid tenantId, string tenantSlug)
        {
            var user = await userManager.FindByEmailAsync(email);
            if (user is null)
            {
                user = new Microsoft.AspNetCore.Identity.IdentityUser
                {
                    UserName = email,
                    Email = email,
                    EmailConfirmed = true
                };
                await userManager.CreateAsync(user, "Admin123$");
            }

            var claims = await userManager.GetClaimsAsync(user);
            if (!claims.Any(c => c.Type == "tenant" && c.Value == tenantId.ToString()))
            {
                await userManager.AddClaimAsync(user, new System.Security.Claims.Claim("tenant", tenantId.ToString()));
            }

            if (!claims.Any(c => c.Type == "tenant_slug" && c.Value == tenantSlug))
            {
                await userManager.AddClaimAsync(user, new System.Security.Claims.Claim("tenant_slug", tenantSlug));
            }
        }

        private static async Task<string> GetAntiforgeryTokenAsync(HttpClient client)
        {
            var res = await client.GetAsync("/login");
            res.EnsureSuccessStatusCode();

            var html = await res.Content.ReadAsStringAsync();
            var match = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"", RegexOptions.IgnoreCase);
            if (!match.Success)
            {
                throw new InvalidOperationException("Antiforgery token was not found in the login page.");
            }

            return match.Groups[1].Value;
        }

        private static async Task AuthenticateAsync(HttpClient client, string host, string email)
        {
            client.DefaultRequestHeaders.Host = host;
            var token = await GetAntiforgeryTokenAsync(client);
            var form = new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = token,
                ["Email"] = email,
                ["Password"] = "Admin123$"
            };

            var login = await client.PostAsync("/auth/login", new FormUrlEncodedContent(form));
            Assert.True(
                login.StatusCode is HttpStatusCode.OK or HttpStatusCode.Found,
                $"Unexpected login status: {(int)login.StatusCode} {login.StatusCode}");
        }

        [Fact]
        public async Task Repeated_Requests_Are_Tenant_Isolated_And_Not_Cached()
        {
            var factory = new TestWebApplicationFactory();
            await SeedAsync(factory.Services, factory.Tenant1Id, factory.Tenant2Id);

            var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });
            await AuthenticateAsync(client, "demo.localhost", "admin1@local");
            var t1Res = await client.GetAsync("/api/companies?page=1&pageSize=50");
            Assert.Equal(HttpStatusCode.OK, t1Res.StatusCode);
            using var t1Doc = JsonDocument.Parse(await t1Res.Content.ReadAsStringAsync());
            var t1Total = t1Doc.RootElement.GetProperty("totalCount").GetInt32();
            Assert.Equal(1, t1Total);

            var t1Again = await client.GetAsync("/api/companies?page=1&pageSize=50");
            Assert.Equal(HttpStatusCode.OK, t1Again.StatusCode);
            AssertNotCached(t1Again);

            await AuthenticateAsync(client, "tenant2.localhost", "admin2@local");
            var t2Res = await client.GetAsync("/api/companies?page=1&pageSize=50");
            Assert.Equal(HttpStatusCode.OK, t2Res.StatusCode);
            using var t2Doc = JsonDocument.Parse(await t2Res.Content.ReadAsStringAsync());
            var t2Total = t2Doc.RootElement.GetProperty("totalCount").GetInt32();
            Assert.Equal(1, t2Total);

            var t2Again = await client.GetAsync("/api/companies?page=1&pageSize=50");
            Assert.Equal(HttpStatusCode.OK, t2Again.StatusCode);
            AssertNotCached(t2Again);
        }

        [Fact]
        public async Task Repeated_Request_Sees_New_Data()
        {
            var factory = new TestWebApplicationFactory();
            await SeedAsync(factory.Services, factory.Tenant1Id, factory.Tenant2Id);

            var client = factory.CreateClient(new WebApplicationFactoryClientOptions
            {
                AllowAutoRedirect = false,
                HandleCookies = true
            });
            await AuthenticateAsync(client, "demo.localhost", "admin1@local");

            var first = await client.GetAsync("/api/companies?page=1&pageSize=50");
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);

            await using (var scope = factory.Services.CreateAsyncScope())
            await using (var db = scope.ServiceProvider.SystemDb())
            {
                db.Companies.Add(new Company { Id = Guid.NewGuid(), Name = "Added later", TenantId = factory.Tenant1Id });
                await db.SaveChangesAsync();
            }

            var second = await client.GetAsync("/api/companies?page=1&pageSize=50");
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
            AssertNotCached(second);
            Assert.Contains("Added later", await second.Content.ReadAsStringAsync());
        }

        private static void AssertNotCached(HttpResponseMessage response)
        {
            Assert.False(response.Headers.Age.HasValue);
            Assert.True(response.Headers.CacheControl?.NoStore);
        }
    }
}
