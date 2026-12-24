namespace Crm.Web.Tests.Postgres
{
    using System.Net;
    using System.Net.Http.Json;
    using System.Net.WebSockets;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Dashboard;
    using Crm.Application.Notifications;
    using Crm.Contracts.Auth;
    using Crm.Domain.Entities;
    using Crm.Domain.Enums;
    using Crm.Application.Services;
    using Crm.Infrastructure.Identity;
    using Crm.Infrastructure.Jobs;
    using Crm.Infrastructure.Multitenancy;
    using Crm.Infrastructure.Persistence;
    using Crm.Infrastructure.Seeding;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;
    using static TwoTenants;

    /// <summary>The way into the public demo, and what a visitor finds there. That nothing can be changed is tested with all other writes.</summary>
    [Collection(PostgresCollection.Name)]
    public class PublicDemoTests(TwoTenants data)
    {
        private const string Demo = PostgresApp.DemoSlug;
        private const string Companies = "/api/companies?page=1&pageSize=100";

        private PostgresApp App => data.App;

        // ---- Entry ----

        [Theory]
        [InlineData(Demo, "/", "/welcome")]
        [InlineData(Demo, "/deals", "/welcome")]
        [InlineData(Demo, "/login", "/welcome")]
        [InlineData("alpha", "/welcome", "/login")]
        [InlineData("alpha", "/", "/login")]
        public async Task Anonymous_Visitor_Lands_On_The_Right_Page(string tenant, string path, string expected)
        {
            var response = await App.Anonymous(tenant).GetAsync(path);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal(expected, new Uri(PostgresApp.Url(tenant), response.Headers.Location!).AbsolutePath);
        }

        [Fact]
        public async Task Landing_Page_Offers_Only_The_Demo_And_Opens_No_Connection()
        {
            var html = await App.Anonymous(Demo).GetStringAsync("/welcome");

            Assert.Equal("/auth/demo", Assert.Single(Regex.Matches(html, "<form[^>]*action=\"([^\"]+)\"")).Groups[1].Value);
            Assert.Single(Regex.Matches(html, "<button"));
            Assert.DoesNotContain("<a ", html);
            Assert.DoesNotContain("password", html, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("blazor.web.js", html);
            Assert.DoesNotContain("http", Regex.Replace(html, "xmlns=\"[^\"]*\"", string.Empty));
        }

        [Fact]
        public async Task Visitor_Gets_A_Short_Session_And_A_Page_Without_Edit_Controls()
        {
            var (visitor, response, _) = await App.TryDemoAsync();

            var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.Contains("Auth", StringComparison.OrdinalIgnoreCase) || c.Contains("Identity", StringComparison.OrdinalIgnoreCase));
            Assert.DoesNotContain("expires=", cookie, StringComparison.OrdinalIgnoreCase);
            var html = await visitor.GetStringAsync("/");
            Assert.Contains("Read-only demo.", html);
            Assert.Contains("Demo visitor", html);
            Assert.DoesNotContain("modalQuickCreate", html);
            Assert.DoesNotContain("draggable=\"true\"", await visitor.GetStringAsync("/deals"));
        }

        [Fact]
        public async Task Demo_Cannot_Be_Entered_Without_The_Form_Or_On_Another_Host()
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await App.Anonymous(Demo).PostAsync("/auth/demo", new FormUrlEncodedContent([]))).StatusCode);

            var alpha = App.Anonymous("alpha");
            var token = Regex.Match(await alpha.GetStringAsync("/login"), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            var elsewhere = await alpha.PostAsync("/auth/demo", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }));
            Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
        }

        [Theory]
        [InlineData(Demo)]
        [InlineData("alpha")]
        public async Task Browsers_Find_An_Icon_Where_They_Look_By_Themselves(string tenant)
        {
            // Responses without a page, such as JSON opened in a tab, cannot name the icon.
            var icon = await App.Anonymous(tenant).GetByteArrayAsync("/favicon.ico");

            Assert.Equal([0, 0, 1, 0], icon[..4]);
        }

        [Theory]
        [InlineData("visitor@demo.example")]
        [InlineData("nora@demo.example")]
        [InlineData(Alice)]
        public async Task Nobody_Signs_In_To_The_Demo_With_A_Password(string email)
        {
            foreach (var password in new[] { string.Empty, PostgresApp.AdminPassword })
            {
                var response = await App.Anonymous(Demo).PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
                Assert.True(response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.BadRequest or HttpStatusCode.Forbidden, response.StatusCode.ToString());
            }
        }

        // ---- Sessions and isolation ----

        [Fact]
        public async Task Sign_Out_Ends_Only_The_Visit_Of_That_Visitor()
        {
            var (first, _, firstCookies) = await App.TryDemoAsync();
            var (second, _, _) = await App.TryDemoAsync();

            await PostgresApp.SignOutAsync(first, "/welcome");

            Assert.Equal(HttpStatusCode.Unauthorized, (await App.GetWithCookiesAsync(Demo, Companies, firstCookies)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await second.GetAsync(Companies)).StatusCode);
        }

        [Fact]
        public async Task Entering_Removes_Expired_Visits_But_No_Other_Sessions()
        {
            var (_, _, old) = await App.TryDemoAsync();
            var (alice, _, _) = await App.SignInAsync("alpha", Alice);
            await App.WithDbAsync(db => db.UserSessions.ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAtUtc, x => x.CreatedAtUtc - DemoTenant.SessionLifetime - TimeSpan.FromMinutes(1))));

            await App.TryDemoAsync();

            Assert.Equal(1, await App.WithDbAsync(db => db.UserSessions.CountAsync(s => s.TenantId == DemoTenant.Id)));
            Assert.Equal(HttpStatusCode.Unauthorized, (await App.GetWithCookiesAsync(Demo, Companies, old)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync(Companies)).StatusCode);
        }

        [Fact]
        public async Task A_Visit_Ends_After_Its_Lifetime_Even_While_Its_Row_Exists()
        {
            var (_, _, cookies) = await App.TryDemoAsync();
            await using var circuit = await TestCircuit.OpenDemoAsync(App);
            await App.WithDbAsync(db => db.UserSessions.Where(s => s.TenantId == DemoTenant.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.CreatedAtUtc, DateTime.UtcNow - DemoTenant.SessionLifetime - TimeSpan.FromMinutes(1))));

            Assert.Equal(HttpStatusCode.Unauthorized, (await App.GetWithCookiesAsync(Demo, Companies, cookies)).StatusCode);
            await using var scope = App.Services.CreateAsyncScope();
            Assert.Null(await scope.ServiceProvider.GetRequiredService<UserSessionService>().ValidateAsync((await circuit.Authentication.GetAuthenticationStateAsync()).User));
        }

        [Fact]
        public async Task Requests_To_The_Demo_Are_Limited_And_Do_Not_Use_Up_The_Private_Host()
        {
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), new() { ["Demo:Enabled"] = "true", ["RateLimiting:DemoPermitLimit"] = "3" });
            var visitor = app.Anonymous(Demo);
            for (var i = 0; i < 3; i++)
            {
                Assert.Equal(HttpStatusCode.OK, (await visitor.GetAsync("/welcome")).StatusCode);
            }

            Assert.Equal(HttpStatusCode.TooManyRequests, (await visitor.GetAsync("/welcome")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await app.Anonymous("alpha").GetAsync("/login")).StatusCode);
        }

        [Fact]
        public async Task Open_Pages_Of_The_Demo_Are_Limited_Per_Address_And_In_Total()
        {
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), new()
            {
                ["Demo:Enabled"] = "true",
                ["RateLimiting:DemoOpenPagesPerAddress"] = "2",
                ["RateLimiting:DemoOpenPages"] = "3"
            });
            using var first = await OpenPageAsync(app, Demo, "198.51.100.1");
            using var second = await OpenPageAsync(app, Demo, "198.51.100.1");

            await AssertRefusedAsync(app, "198.51.100.1");
            using var third = await OpenPageAsync(app, Demo, "198.51.100.2");
            await AssertRefusedAsync(app, "198.51.100.2");

            // Neither other requests nor the private host wait for a free place.
            Assert.Equal(HttpStatusCode.OK, (await app.SendFromAsync("198.51.100.1", $"https://{Demo}.{PostgresApp.BaseDomain}/welcome")).StatusCode);
            using var elsewhere = await OpenPageAsync(app, "alpha", "198.51.100.1");

            // Closing a page frees its place.
            first.Abort();
            using var next = await RetryAsync(() => OpenPageAsync(app, Demo, "198.51.100.2"));
            Assert.Equal(WebSocketState.Open, next.State);
        }

        [Theory]
        [InlineData(Demo, "/_blazor", HttpStatusCode.BadRequest)]
        [InlineData(Demo, "/_BLAZOR/", HttpStatusCode.BadRequest)]
        [InlineData("alpha", "/_blazor", HttpStatusCode.OK)]
        public async Task Long_Polling_Does_Not_Get_Around_The_Limit_Of_Open_Pages(string tenant, string path, HttpStatusCode expected)
        {
            var client = App.Anonymous(tenant);
            using var connection = JsonDocument.Parse(await (await client.PostAsync("/_blazor/negotiate?negotiateVersion=1", null)).Content.ReadAsStringAsync());

            Assert.Equal(expected, (await client.GetAsync($"{path}?id={connection.RootElement.GetProperty("connectionToken").GetString()}")).StatusCode);
        }

        [Fact]
        public async Task Visitor_Sees_Only_The_Demo_And_Other_Tenants_Do_Not_See_It()
        {
            var (visitor, _, cookies) = await App.TryDemoAsync();

            Assert.Equal(14, (await NamesAsync(visitor)).Count);
            foreach (var foreign in new[] { $"companies/{data.Alpha.Company.Id}", $"contacts/{data.Alpha.Contact.Id}", $"deals/{data.Beta.Deal.Id}" })
            {
                Assert.Equal(HttpStatusCode.NotFound, (await visitor.GetAsync($"/api/{foreign}")).StatusCode);
            }

            Assert.NotEqual(HttpStatusCode.OK, (await App.GetWithCookiesAsync("alpha", Companies, cookies)).StatusCode);

            var (alice, _, aliceCookies) = await App.SignInAsync("alpha", Alice);
            Assert.DoesNotContain(await NamesAsync(alice), name => name == "Tarnwick Robotics");
            Assert.NotEqual(HttpStatusCode.OK, (await App.GetWithCookiesAsync(Demo, Companies, aliceCookies)).StatusCode);
        }

        [Fact]
        public async Task Reminders_Do_Not_Fill_A_Shared_Inbox()
        {
            await ActivatorUtilities.CreateInstance<RemindersSweepJob>(App.Services).Execute(null!);

            await using var circuit = await TestCircuit.OpenDemoAsync(App);
            Assert.Equal(0, await circuit.Services.GetRequiredService<Crm.Web.Services.NotificationsService>().GetUnreadCountAsync(default));
        }

        [Fact]
        public async Task Dashboard_Adds_Up_And_Leaves_Out_Other_Tenants_And_Currencies()
        {
            var now = DateTime.UtcNow;
            await PublicDemo.RefreshAsync(App.Services, now);
            await using var circuit = await TestCircuit.OpenDemoAsync(App);
            var deals = await circuit.Services.GetRequiredService<CrmDbContext>().Deals.AsNoTracking().ToListAsync();
            var open = deals.Where(d => d.Status == DealStatus.Open).ToList();
            var won = deals.Where(d => d.Status == DealStatus.Won && d.CloseDate <= now).ToList();

            var summary = await circuit.Services.GetRequiredService<IDashboardService>().GetSummaryAsync(now);

            Assert.Equal(("USD", 0), (summary.Currency, summary.OtherCurrencyDeals));
            Assert.Equal((17, 578_300m), (summary.OpenDeals, summary.OpenValue));
            Assert.Equal(open.Sum(d => d.Amount * d.Probability / 100m), summary.WeightedValue);
            Assert.Equal(summary.OpenValue, summary.OpenByStage.Sum(s => s.Value));
            Assert.Equal(12, summary.WonByMonth.Count);
            Assert.Equal(won.Sum(d => d.Amount), summary.WonByMonth.Sum(m => m.Won));
            Assert.Equal(summary.WonThisMonth, summary.WonByMonth[^1].Won);
            Assert.Equal(won.Sum(d => d.Amount), summary.TopOwners.Sum(o => o.Won));

            await using var alice = await TestCircuit.OpenAsync(App, "alpha", Alice);
            var before = await alice.Services.GetRequiredService<IDashboardService>().GetSummaryAsync(now);
            var foreign = Guid.NewGuid();
            await App.WithDbAsync(async db =>
            {
                db.Deals.Add(new Deal { Id = foreign, TenantId = data.Alpha.Tenant.Id, StageId = data.Alpha.Stage.Id, Title = "Other currency", Currency = "ZAR", Amount = 9_999 });
                return await db.SaveChangesAsync();
            });
            try
            {
                var after = await alice.Services.GetRequiredService<IDashboardService>().GetSummaryAsync(now);
                Assert.Equal((before.OpenValue, before.OtherCurrencyDeals + 1), (after.OpenValue, after.OtherCurrencyDeals));
            }
            finally
            {
                await App.WithDbAsync(db => db.Deals.IgnoreQueryFilters().Where(d => d.Id == foreign).ExecuteDeleteAsync());
            }
        }

        [Fact]
        public async Task A_Deal_That_Is_Won_Early_Counts_From_Today_In_Its_Currency()
        {
            await using var alice = await TestCircuit.OpenAsync(App, "alpha", Alice);
            var deals = alice.Services.GetRequiredService<IDealService>();
            var dashboard = alice.Services.GetRequiredService<IDashboardService>();
            var deal = await deals.UpsertAsync(new Deal { StageId = data.Alpha.Stage.Id, Title = "Early", Currency = data.Alpha.Deal.Currency.ToLowerInvariant(), Amount = 700, CloseDate = DateTime.UtcNow.Date.AddDays(20) });
            try
            {
                var before = await dashboard.GetSummaryAsync(DateTime.UtcNow);

                deal.Status = DealStatus.Won;
                await deals.UpsertAsync(deal);

                var after = await dashboard.GetSummaryAsync(DateTime.UtcNow);
                Assert.Equal((before.WonThisMonth + 700, before.OpenValue - 700, 0), (after.WonThisMonth, after.OpenValue, after.OtherCurrencyDeals));
                Assert.Equal(DateTime.UtcNow.Date, (await deals.GetByIdAsync(deal.Id)).CloseDate);
            }
            finally
            {
                await deals.DeleteAsync(deal.Id);
            }
        }

        // ---- Seed ----

        [Fact]
        public async Task Refreshing_Moves_Dates_But_Never_Adds_Or_Keeps_Records()
        {
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), new() { ["Demo:Enabled"] = "true" });
            var day = new DateTime(2027, 1, 1, 10, 0, 0, DateTimeKind.Utc);
            await PublicDemo.RefreshAsync(app.Services, day);
            var (first, ids) = await SnapshotAsync(app);
            Assert.Equal(1 + 5 + 14 + 25 + 37 + 20 + 16, ids.Count);

            await PublicDemo.RefreshAsync(app.Services, day.AddHours(9));
            Assert.Equal(first, (await SnapshotAsync(app)).Text);

            foreach (var later in new[] { 1, 27, 58, 365 })
            {
                var today = day.AddDays(later);
                await app.WithDbAsync(async db =>
                {
                    db.Add(new Company { TenantId = DemoTenant.Id, Name = "Does not belong here" });
                    await db.SaveChangesAsync();
                    return 0;
                });

                await PublicDemo.RefreshAsync(app.Services, today);

                Assert.Equal(ids, (await SnapshotAsync(app)).Ids);
                var deals = await app.WithDbAsync(db => db.Deals.IgnoreQueryFilters().Where(d => d.TenantId == DemoTenant.Id).ToListAsync());
                Assert.All(deals, d => Assert.Equal(d.Status == DealStatus.Open, d.CloseDate > today));
                Assert.Contains(deals, d => d.Status == DealStatus.Won && d.CloseDate >= new DateTime(today.Year, today.Month, 1, 0, 0, 0, DateTimeKind.Utc));
            }
        }

        [Fact]
        public async Task Restart_Does_Not_Duplicate_And_Switching_Off_Ends_Every_Visit()
        {
            var database = await data.Server.NewDatabaseAsync();
            HashSet<Guid> ids;
            await using (var app = new PostgresApp(database, new() { ["Demo:Enabled"] = "true" }))
            {
                ids = (await SnapshotAsync(app)).Ids;
                await app.TryDemoAsync();
            }

            await using (var restarted = new PostgresApp(database, new() { ["Demo:Enabled"] = "true" }))
            {
                Assert.Equal(ids, (await SnapshotAsync(restarted)).Ids);
                Assert.Equal((2, 5), await restarted.WithDbAsync(async db => (await db.Tenants.CountAsync(), await db.Users.CountAsync())));
                Assert.Equal(1, await restarted.WithDbAsync(db => db.UserSessions.CountAsync()));
            }

            await using var off = new PostgresApp(database);
            Assert.Equal(0, await off.WithDbAsync(db => db.UserSessions.CountAsync()));
            Assert.Equal("/login", (await off.Anonymous(Demo).GetAsync("/welcome")).Headers.Location!.AbsolutePathOrText());
            var client = off.Anonymous(Demo);
            var token = Regex.Match(await client.GetStringAsync("/login"), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsync("/auth/demo", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = token }))).StatusCode);
        }

        [Fact]
        public async Task Demo_Never_Takes_Over_The_Tenant_Of_Someone_Else()
        {
            var database = await data.Server.NewDatabaseAsync();
            await using (var same = new PostgresApp(database, new() { ["Demo:Enabled"] = "true", ["Demo:TenantSlug"] = "alpha" }))
            {
                Assert.Contains("Demo:TenantSlug", Assert.Throws<InvalidOperationException>(() => same.Services).Message);
            }

            await using (var app = new PostgresApp(database))
            {
                await app.WithDbAsync(async db =>
                {
                    db.Tenants.Add(new Tenant { Id = Guid.NewGuid(), Slug = "customer", Name = "Customer" });
                    return await db.SaveChangesAsync();
                });
            }

            await using var taken = new PostgresApp(database, new() { ["Demo:Enabled"] = "true", ["Demo:TenantSlug"] = "customer" });
            Assert.Contains("another tenant", Assert.Throws<InvalidOperationException>(() => taken.Services).Message);
        }

        // ---- The system's way around the permission check ----

        [Fact]
        public async Task Only_The_Seeders_Use_The_System_Context()
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (!Directory.Exists(Path.Combine(root!.FullName, "src")))
            {
                root = root.Parent;
            }

            var users = Directory.EnumerateFiles(Path.Combine(root.FullName, "src"), "*.*", SearchOption.AllDirectories)
                .Where(f => f.EndsWith(".cs", StringComparison.Ordinal) || f.EndsWith(".razor", StringComparison.Ordinal))
                .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(part => part is "obj" or "bin" or "node_modules"))
                .Where(f => File.ReadAllText(f).Contains(nameof(SystemTenantProvider), StringComparison.Ordinal))
                .Select(Path.GetFileName)
                .Order();
            Assert.Equal(["CrmDbContext.cs", "DemoDataSeeder.cs", "IdentitySeeder.cs", "PublicDemo.cs", "SandboxWorkspaceService.cs", "SystemTenantProvider.cs"], users);

            await using var scope = App.Services.CreateAsyncScope();
            Assert.IsNotType<SystemTenantProvider>(scope.ServiceProvider.GetRequiredService<ITenantProvider>());
            Assert.Null(scope.ServiceProvider.GetService<SystemTenantProvider>());
        }

        // ---- Helpers ----

        private static async Task<WebSocket> OpenPageAsync(PostgresApp app, string tenant, string address)
        {
            var client = app.Server.CreateWebSocketClient();
            client.ConfigureRequest = request => request.HttpContext.Connection.RemoteIpAddress = IPAddress.Parse(address);
            return await client.ConnectAsync(new Uri($"wss://{tenant}.{PostgresApp.BaseDomain}/_blazor"), CancellationToken.None);
        }

        private static async Task AssertRefusedAsync(PostgresApp app, string address)
            => Assert.Contains("429", (await Assert.ThrowsAsync<InvalidOperationException>(() => OpenPageAsync(app, Demo, address))).Message);

        private static async Task<WebSocket> RetryAsync(Func<Task<WebSocket>> open)
        {
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    return await open();
                }
                catch (InvalidOperationException) when (attempt < 50)
                {
                    await Task.Delay(100);
                }
            }
        }

        private static async Task<List<string>> NamesAsync(HttpClient client)
        {
            using var json = JsonDocument.Parse(await client.GetStringAsync(Companies));
            return json.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("name").GetString()!).ToList();
        }

        private static Task<(string Text, HashSet<Guid> Ids)> SnapshotAsync(PostgresApp app) => app.WithDbAsync(async db =>
        {
            var records = new List<object>();
            async Task AddAsync<T>(IQueryable<T> rows)
                where T : class
                => records.AddRange(await rows.IgnoreQueryFilters().AsNoTracking().Where(r => EF.Property<Guid>(r, "TenantId") == DemoTenant.Id).OrderBy(r => EF.Property<Guid>(r, "Id")).ToListAsync());

            await AddAsync(db.Pipelines);
            await AddAsync(db.Stages);
            await AddAsync(db.Companies);
            await AddAsync(db.Contacts);
            await AddAsync(db.Deals);
            await AddAsync(db.Activities);
            await AddAsync(db.Tasks);
            await AddAsync(db.Attachments);
            return (string.Join('\n', records.Select(r => JsonSerializer.Serialize(r, r.GetType()))), records.Select(r => ((BaseEntity)r).Id).ToHashSet());
        });
    }

    internal static class LocationExtensions
    {
        public static string AbsolutePathOrText(this Uri location) => location.IsAbsoluteUri ? location.AbsolutePath : location.OriginalString;
    }
}
