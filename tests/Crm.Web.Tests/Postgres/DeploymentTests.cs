namespace Crm.Web.Tests.Postgres
{
    using System.Net;
    using System.Net.Http.Json;
    using System.Security.Claims;
    using Crm.Application.Common.Behaviors;
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Companies;
    using Crm.Application.Services;
    using Crm.Contracts.Auth;
    using Crm.Domain.Entities;
    using Crm.Domain.Enums;
    using Crm.Infrastructure.Identity;
    using Crm.Infrastructure.Persistence;
    using Crm.Web.Infrastructure;
    using MediatR;
    using Microsoft.AspNetCore.Components.Authorization;
    using Microsoft.AspNetCore.Http.Connections;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.AspNetCore.SignalR.Client;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;
    using static TwoTenants;

    /// <summary>Transport, session and startup rules of the deployed configuration.</summary>
    [Collection(PostgresCollection.Name)]
    public class DeploymentTests(TwoTenants data)
    {
        private const string TrustedProxy = "10.0.0.2";
        private const string Stranger = "203.0.113.9";
        private const string Http = "http://alpha.crm.test";

        [Fact]
        public async Task Forwarded_Scheme_Is_Honored_Only_From_The_Trusted_Proxy()
        {
            var direct = await data.App.SendFromAsync(Stranger, $"{Http}/login");
            var spoofed = await data.App.SendFromAsync(Stranger, $"{Http}/login", null, ("X-Forwarded-Proto", "https"));
            var proxied = await data.App.SendFromAsync(TrustedProxy, $"{Http}/login", null, ("X-Forwarded-Proto", "https"), ("X-Forwarded-For", Stranger));

            Assert.Equal(HttpStatusCode.TemporaryRedirect, direct.StatusCode);
            Assert.Equal("https://alpha.crm.test/login", direct.Headers.Location?.OriginalString);
            Assert.Equal(HttpStatusCode.TemporaryRedirect, spoofed.StatusCode);
            Assert.Equal(HttpStatusCode.OK, proxied.StatusCode);
            Assert.True(proxied.Headers.Contains("Strict-Transport-Security"));
        }

        [Fact]
        public async Task Forwarded_Host_Cannot_Select_The_Tenant()
        {
            var response = await data.App.SendFromAsync(TrustedProxy, "http://unknown.crm.test/login", null, ("X-Forwarded-Proto", "https"), ("X-Forwarded-Host", "alpha.crm.test"));

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        [Fact]
        public async Task Hosts_Outside_The_Allow_List_Are_Refused()
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await data.App.SendFromAsync(Stranger, "https://alpha.evil.test/login")).StatusCode);
        }

        [Theory]
        [InlineData("/health/live")]
        [InlineData("/health/ready")]
        public async Task Health_Probe_Works_Over_Plain_Http_Without_A_Tenant(string path)
        {
            Assert.Equal(HttpStatusCode.OK, (await data.App.SendFromAsync(TrustedProxy, $"http://probe.crm.test{path}")).StatusCode);
        }

        [Fact]
        public async Task Cookies_Are_Secure_And_Bound_To_The_Host()
        {
            var loginPage = await data.App.Anonymous("alpha").GetAsync("/login");
            var (_, login, _) = await data.App.SignInAsync("alpha", Alice);

            var cookies = loginPage.Headers.GetValues("Set-Cookie").Concat(login.Headers.GetValues("Set-Cookie")).Select(c => c.ToLowerInvariant()).ToArray();
            Assert.Contains(cookies, c => c.StartsWith("__host-blazorcrm.auth="));
            Assert.Contains(cookies, c => c.StartsWith("__host-blazorcrm.antiforgery="));
            Assert.All(cookies, c =>
            {
                Assert.StartsWith("__host-", c);
                Assert.Contains("; secure", c);
                Assert.Contains("; httponly", c);
                Assert.Contains("; samesite=strict", c);
                Assert.DoesNotContain("; domain=", c);
            });
        }

        [Fact]
        public async Task Sign_In_Attempts_Are_Limited_Per_Client_Address()
        {
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), new() { ["RateLimiting:AuthPermitLimit"] = "3" });
            var attempt = new LoginRequest("nobody@alpha.test", "wrong");
            Task<HttpResponseMessage> Try(string client, string path = "/api/auth/login")
                => app.SendFromAsync(TrustedProxy, Http + path, attempt, ("X-Forwarded-Proto", "https"), ("X-Forwarded-For", client));

            for (var i = 0; i < 3; i++)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await Try("198.51.100.1")).StatusCode);
            }

            Assert.Equal(HttpStatusCode.TooManyRequests, (await Try("198.51.100.1")).StatusCode);
            Assert.Equal(HttpStatusCode.TooManyRequests, (await Try("198.51.100.1", "/api/auth/refresh")).StatusCode);
            var form = await Try("198.51.100.1", "/auth/login");
            Assert.Equal(HttpStatusCode.TooManyRequests, form.StatusCode);
            Assert.Contains("Too many requests", await form.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Unauthorized, (await Try("198.51.100.2")).StatusCode);

            // An IPv6 client usually owns a whole /64, so another address in it is the same client.
            for (var i = 0; i < 3; i++)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await Try($"2001:db8:1:2::{i + 1}")).StatusCode);
            }

            Assert.Equal(HttpStatusCode.TooManyRequests, (await Try("2001:db8:1:2:ffff::9")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await Try("2001:db8:1:3::1")).StatusCode);

            // Without the trusted proxy a forged address does not give a fresh allowance.
            for (var i = 0; i < 3; i++)
            {
                await app.SendFromAsync(Stranger, "https://alpha.crm.test/api/auth/login", attempt, ("X-Forwarded-For", $"198.51.100.{10 + i}"));
            }

            var forged = await app.SendFromAsync(Stranger, "https://alpha.crm.test/api/auth/login", attempt, ("X-Forwarded-For", "198.51.100.20"));
            Assert.Equal(HttpStatusCode.TooManyRequests, forged.StatusCode);
        }

        [Fact]
        public async Task Session_Ends_When_Membership_Or_Password_Changes()
        {
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), new() { ["Session:RevalidationSeconds"] = "5" });
            var tenant = await app.WithDbAsync(db => db.Tenants.SingleAsync());
            await app.AddUserAsync("one@alpha.test", "User", tenant);
            await app.AddUserAsync("two@alpha.test", "User", tenant);
            var (one, _, _) = await app.SignInAsync("alpha", "one@alpha.test");
            var (two, _, _) = await app.SignInAsync("alpha", "two@alpha.test");
            var oneToken = await app.GetTokenAsync("alpha", "one@alpha.test");
            var twoToken = await app.GetTokenAsync("alpha", "two@alpha.test");
            async Task<LoginResponse?> RefreshAsync(LoginResponse token)
            {
                var response = await app.Anonymous("alpha").PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(token.RefreshToken));
                return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<LoginResponse>() : null;
            }

            oneToken = (await RefreshAsync(oneToken))!;
            twoToken = (await RefreshAsync(twoToken))!;
            Assert.Equal(HttpStatusCode.OK, (await one.GetAsync("/companies")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await one.GetAsync("/companies")).StatusCode); // the renewed cookie works too
            Assert.Equal(HttpStatusCode.OK, (await two.GetAsync("/companies")).StatusCode);

            await using (var scope = app.Services.CreateAsyncScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
                await users.RemoveClaimAsync((await users.FindByEmailAsync("one@alpha.test"))!, new Claim("tenant", tenant.Id.ToString()));
                Assert.True((await users.ChangePasswordAsync((await users.FindByEmailAsync("two@alpha.test"))!, PostgresApp.AdminPassword, "Another-Synthetic-1!")).Succeeded);
            }

            Assert.Equal(HttpStatusCode.Redirect, (await one.GetAsync("/companies")).StatusCode);
            Assert.Equal(HttpStatusCode.Redirect, (await two.GetAsync("/companies")).StatusCode);
            Assert.Null(await RefreshAsync(oneToken));
            Assert.Null(await RefreshAsync(twoToken));
        }

        [Fact]
        public async Task Hub_Connection_Ends_And_Cannot_Return_After_Membership_Is_Lost()
        {
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), new() { ["Session:RevalidationSeconds"] = "5" });
            var tenant = await app.WithDbAsync(db => db.Tenants.SingleAsync());
            await app.AddUserAsync("one@alpha.test", "User", tenant);
            var (_, _, cookies) = await app.SignInAsync("alpha", "one@alpha.test");
            await using var connection = new HubConnectionBuilder()
                .WithUrl(new Uri(PostgresApp.Url("alpha"), "/hubs/notifications"), o =>
                {
                    o.Transports = HttpTransportType.LongPolling;
                    o.HttpMessageHandlerFactory = _ => app.Server.CreateHandler();
                    o.Headers["Cookie"] = cookies;
                })
                .Build();
            var closed = new TaskCompletionSource();
            connection.Closed += _ =>
            {
                closed.TrySetResult();
                return Task.CompletedTask;
            };
            await connection.StartAsync();

            await using (var scope = app.Services.CreateAsyncScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
                await users.RemoveClaimAsync((await users.FindByEmailAsync("one@alpha.test"))!, new Claim("tenant", tenant.Id.ToString()));
            }

            await closed.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await Assert.ThrowsAnyAsync<Exception>(() => connection.StartAsync());
        }

        // ---- Startup ----

        [Theory]
        [InlineData("Jwt:Key", null)]
        [InlineData("Jwt:Key", "CHANGE_ME_TO_A_LONG_RANDOM_SECRET_KEY")]
        [InlineData("Seed:AdminPassword", IdentitySeeder.PublishedAdminPassword)]
        [InlineData("Seed:AdminPassword", null)] // the first start needs one to create the administrator
        [InlineData("AllowedHosts", "*")]
        [InlineData("ReverseProxy:KnownProxies:0", null)]
        public async Task Application_Refuses_To_Start_With_An_Unsafe_Setting(string key, string? value)
        {
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), new() { [key] = value });

            var error = Assert.Throws<InvalidOperationException>(() => app.Services);

            Assert.Contains(key.Split(":0")[0], error.Message);
        }

        [Fact]
        public async Task Application_Refuses_To_Start_While_The_Admin_Has_The_Published_Password()
        {
            var database = await data.Server.NewDatabaseAsync();
            await using (var app = new PostgresApp(database))
            await using (var scope = app.Services.CreateAsyncScope())
            {
                var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
                var admin = (await users.FindByEmailAsync(Alice))!;
                Assert.True((await users.ChangePasswordAsync(admin, PostgresApp.AdminPassword, IdentitySeeder.PublishedAdminPassword)).Succeeded);
            }

            await using var restarted = new PostgresApp(database);
            Assert.Contains("publicly known", Assert.Throws<InvalidOperationException>(() => restarted.Services).Message);
        }

        [Fact]
        public async Task Application_Refuses_To_Give_The_Admin_Of_Another_Tenant_A_Second_One()
        {
            var database = await data.Server.NewDatabaseAsync();
            await using var app = new PostgresApp(database);
            await app.AddUserAsync("reader@alpha.test", "User", await app.WithDbAsync(db => db.Tenants.SingleAsync()));

            await using var restarted = new PostgresApp(database, new() { ["Tenancy:DefaultTenantSlug"] = "gamma", ["Seed:AdminEmail"] = "reader@alpha.test" });
            Assert.Contains("another tenant", Assert.Throws<InvalidOperationException>(() => restarted.Services).Message);
            await app.WithUsersAsync("reader@alpha.test", async (users, user) =>
            {
                Assert.Equal("User", Assert.Single(await users.GetRolesAsync(user)));
                Assert.Single(await users.GetClaimsAsync(user), c => c.Type == "tenant");
            });
        }

        // ---- Scopes without a request: circuits and direct data access ----

        [Fact]
        public async Task Circuit_Has_The_Tenant_Of_Its_User_And_Loses_It_On_Sign_Out()
        {
            await using var circuit = await TestCircuit.OpenAsync(data.App, "beta", Bob);
            var services = circuit.Services;
            var db = services.GetRequiredService<CrmDbContext>();
            var mediator = services.GetRequiredService<IMediator>();

            Assert.All(await db.Companies.Select(c => c.TenantId).ToListAsync(), id => Assert.Equal(data.Beta.Tenant.Id, id));
            var created = await mediator.Send(new CreateCompany("Circuit", null, null));
            Assert.Equal(data.Beta.Tenant.Id, (await db.Companies.SingleAsync(c => c.Id == created)).TenantId);

            circuit.SetUser(new ClaimsPrincipal(new ClaimsIdentity()));
            await Assert.ThrowsAsync<InvalidOperationException>(() => db.Companies.ToListAsync());
            await Assert.ThrowsAsync<PermissionDeniedException>(() => mediator.Send(new CreateCompany("Too late", null, null)));
        }

        [Fact]
        public async Task Rejected_Write_Does_Not_Block_Later_Writes_In_The_Same_Circuit()
        {
            await using var circuit = await TestCircuit.OpenAsync(data.App, "alpha", Alice);
            var tenant = data.Alpha.Tenant;
            var activities = circuit.Services.GetRequiredService<IActivityService>();
            Activity About(Company company) => new() { Type = ActivityType.Note, RelatedTo = RelatedToType.Company, RelatedId = company.Id };

            await Assert.ThrowsAsync<TenantIsolationException>(() => activities.UpsertAsync(About(data.Beta.Company)));
            var saved = await activities.UpsertAsync(About(data.Alpha.Company));

            Assert.Equal(tenant.Id, (await activities.GetByIdAsync(saved.Id)).TenantId);
        }

        [Fact]
        public async Task Data_Layer_Rejects_Writes_Outside_The_Active_Tenant()
        {
            async Task<string> TryAsync(Func<CrmDbContext, Task> change)
            {
                await using var circuit = await TestCircuit.OpenAsync(data.App, "alpha", Alice);
                var db = circuit.Services.GetRequiredService<CrmDbContext>();
                await change(db);
                return (await Assert.ThrowsAsync<TenantIsolationException>(() => db.SaveChangesAsync())).Message;
            }

            Task<Company> Load(CrmDbContext db, TenantData owner) => db.Companies.IgnoreQueryFilters().SingleAsync(c => c.Id == owner.Company.Id);

            Assert.Contains("belongs to another", await TryAsync(db => Task.FromResult(db.Add(new Company { Name = "Forged", TenantId = data.Beta.Tenant.Id }))));
            Assert.Contains("belongs to another", await TryAsync(async db => (await Load(db, data.Beta)).Name = "Changed"));
            Assert.Contains("belongs to another", await TryAsync(async db => db.Remove(await Load(db, data.Beta))));
            Assert.Contains("cannot be moved", await TryAsync(async db => (await Load(db, data.Alpha)).TenantId = data.Beta.Tenant.Id));

            // The synchronous overload cannot run the checks, so it must not be a way around them.
            await data.App.WithDbAsync(db =>
            {
                db.Add(new Company { Name = "Sync", TenantId = data.Alpha.Tenant.Id });
                Assert.Throws<NotSupportedException>(() => db.SaveChanges());
                return Task.FromResult(true);
            });
        }

        [Fact]
        public void Commands_That_Change_Data_Declare_A_Permission()
        {
            var unprotected = typeof(CreateCompany).Assembly.GetTypes()
                .Where(t => typeof(IBaseRequest).IsAssignableFrom(t) && System.Text.RegularExpressions.Regex.IsMatch(t.Name, "^(Create|Update|Delete|Import|Move|Upload)"))
                .Where(t => t.GetCustomAttributes(typeof(RequiresPermissionAttribute), true).Length == 0)
                .Select(t => t.Name);

            Assert.Empty(unprotected);
        }
    }
}
