namespace Crm.Web.Tests.Postgres
{
    using System.Collections.Concurrent;
    using System.Net;
    using System.Net.Http.Headers;
    using System.Net.Http.Json;
    using System.Security.Claims;
    using System.Text;
    using System.Text.Json;
    using System.Text.RegularExpressions;
    using Crm.Application.Common.Behaviors;
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Files;
    using Crm.Application.Notifications;
    using Crm.Application.Services;
    using Crm.Domain.Entities;
    using Crm.Domain.Enums;
    using Crm.Infrastructure.Files;
    using Crm.Infrastructure.Identity;
    using Crm.Infrastructure.Jobs;
    using Crm.Infrastructure.Persistence;
    using Crm.Infrastructure.Sandbox;
    using Crm.Infrastructure.Security;
    using Crm.Web.Components.Pages;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.DependencyInjection;
    using static MutationAuthorizationTests;
    using static TwoTenants;

    /// <summary>An instance that offers temporary workspaces, with generous limits. It has a private tenant, alpha, as well.</summary>
    public sealed class SandboxDemo(TwoTenants data) : IAsyncLifetime
    {
        public PostgresApp App { get; private set; } = null!;

        public static Dictionary<string, string?> Settings(params (string Name, object Value)[] sandbox)
        {
            var settings = new Dictionary<string, string?>
            {
                ["Demo:Enabled"] = "true",
                ["Demo:Sandbox:Enabled"] = "true",
                ["Demo:Sandbox:MaxWorkspaces"] = "100",
                ["Demo:Sandbox:MaxWorkspacesPerAddress"] = "100",
                ["RateLimiting:SandboxPermitLimit"] = "10000"
            };
            foreach (var (name, value) in sandbox)
            {
                settings[$"Demo:Sandbox:{name}"] = value.ToString();
            }

            return settings;
        }

        public async Task InitializeAsync()
            => App = new PostgresApp(await data.Server.NewDatabaseAsync(), Settings(("MaxRecords", 5000), ("MaxChanges", 20_000), ("MaxFiles", 100)));

        public async Task DisposeAsync() => await App.DisposeAsync();
    }

    /// <summary>
    /// The interactive demo: a temporary workspace for every visitor. Two visitors at the same time, what they can
    /// do in their own workspace and cannot do in any other, the limits, and how a workspace ends.
    /// </summary>
    [Collection(PostgresCollection.Name)]
    public class SandboxTests(TwoTenants data, SandboxDemo demo) : IClassFixture<SandboxDemo>
    {
        private const string Demo = PostgresApp.DemoSlug;
        private const string Companies = "/api/companies?page=1&pageSize=100";

        private PostgresApp App => demo.App;

        private sealed record Visitor(PostgresApp App, HttpClient Client, string Cookies, SandboxWorkspace Workspace)
        {
            public Guid TenantId => Workspace.TenantId;

            public string Folder => SandboxWorkspace.SlugFor(TenantId);

            public Task<TestCircuit> OpenCircuitAsync() => TestCircuit.OpenAsync(App, Client, Cookies);

            public Task<HttpResponseMessage> CopyOfCookieAsync(string path, string tenant = Demo) => App.GetWithCookiesAsync(tenant, path, Cookies);

            public Task<Target> NewTargetAsync() => MutationAuthorizationTests.NewTargetAsync(App, TenantId, Folder, Guid.Parse(Workspace.UserId));

            public Task<string> SnapshotAsync() => MutationAuthorizationTests.SnapshotAsync(App, Folder, TenantId);
        }

        // ---- Entry ----

        [Fact]
        public async Task Try_Demo_Gives_Each_Visitor_An_Own_Workspace_With_Sample_Data()
        {
            var (_, response, _) = await App.TrySandboxAsync();
            var a = await EnterAsync();
            var b = await EnterAsync();

            Assert.NotEqual(a.TenantId, b.TenantId);
            Assert.NotEqual(a.Workspace.UserId, b.Workspace.UserId);
            var cookie = Assert.Single(response.Headers.GetValues("Set-Cookie"), c => c.Contains("Auth", StringComparison.Ordinal));
            Assert.DoesNotContain("expires", cookie, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(TimeSpan.FromMinutes(60), a.Workspace.ExpiresAtUtc - a.Workspace.CreatedAtUtc);

            var (idsA, idsB) = (await IdsAsync(a.Client), await IdsAsync(b.Client));
            Assert.Equal((14, 14), (idsA.Count, idsB.Count));
            Assert.Empty(idsA.Intersect(idsB));

            await App.WithDbAsync(async db =>
            {
                var tenant = a.TenantId.ToString();
                var users = await db.Users.Where(u => db.UserClaims.Any(c => c.UserId == u.Id && c.ClaimValue == tenant)).ToListAsync();
                Assert.Equal(3, users.Count);
                Assert.All(users, u => Assert.True(u.PasswordHash is null && u.Email!.EndsWith("@sandbox.example", StringComparison.Ordinal)));
                var role = Assert.Single(await db.UserRoles.Where(r => users.Select(u => u.Id).Contains(r.UserId)).ToListAsync());
                Assert.Equal((a.Workspace.UserId, "Manager"), (role.UserId, (await db.Roles.SingleAsync(r => r.Id == role.RoleId)).Name));
                Assert.Equal(0, await db.AuditEntries.CountAsync(e => e.TenantId == a.TenantId));
                Assert.Equal(0, await db.RefreshTokens.CountAsync());
                return 0;
            });

            var page = await a.Client.GetStringAsync("/");
            Assert.Contains("Demo workspace", page, StringComparison.Ordinal);
            Assert.Contains("60 min left", page, StringComparison.Ordinal);
        }

        [Fact]
        public async Task Landing_Page_Offers_A_Workspace_And_Returns_To_An_Open_One()
        {
            var html = await App.Anonymous(Demo).GetStringAsync("/welcome");
            Assert.Equal(["/auth/sandbox", "/auth/demo"], Regex.Matches(html, "<form[^>]*action=\"([^\"]+)\"").Select(m => m.Groups[1].Value));
            Assert.Contains("After 60 minutes it is deleted", html, StringComparison.Ordinal);
            Assert.Contains("are in use", await App.Anonymous(Demo).GetStringAsync("/welcome?r=full"), StringComparison.Ordinal);

            var a = await EnterAsync();
            Assert.Contains("Continue in your workspace", await a.Client.GetStringAsync("/welcome"), StringComparison.Ordinal);

            // Pressing "Try demo" again, for example in a second tab, keeps the workspace. Only the explicit wish replaces it.
            Assert.Equal("/", await PostAsync(a.Client, "/auth/sandbox"));
            Assert.Equal(HttpStatusCode.OK, (await a.CopyOfCookieAsync(Companies)).StatusCode);

            Assert.Equal("/", await PostAsync(a.Client, "/auth/sandbox", ("fresh", "1")));
            Assert.Equal(HttpStatusCode.Unauthorized, (await a.CopyOfCookieAsync(Companies)).StatusCode);
            await AssertGoneAsync(App, a);
            Assert.Equal(14, (await IdsAsync(a.Client)).Count);
        }

        [Fact]
        public async Task A_Workspace_Is_Offered_Only_By_The_Demo_Host_Of_An_Instance_That_Enables_It()
        {
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(data.App, Demo, "/welcome"));
            Assert.Equal(HttpStatusCode.NotFound, await StatusAsync(App, "alpha", "/login"));
            Assert.Equal(HttpStatusCode.BadRequest, (await App.Anonymous(Demo).PostAsync("/auth/sandbox", new FormUrlEncodedContent([]))).StatusCode);
            Assert.NotEqual(HttpStatusCode.Redirect, (await App.Anonymous(Demo).GetAsync("/auth/sandbox")).StatusCode);

            static async Task<HttpStatusCode> StatusAsync(PostgresApp app, string tenant, string page)
            {
                var client = app.Anonymous(tenant);
                return (await client.PostAsync("/auth/sandbox", await FormAsync(client, page))).StatusCode;
            }
        }

        [Fact]
        public async Task Nothing_In_The_Request_Chooses_The_Workspace()
        {
            var b = await EnterAsync();
            var client = App.Anonymous(Demo);
            Assert.Equal("/", await PostAsync(client, $"/auth/sandbox?tenant={b.TenantId}&tenantId={b.TenantId}", ("tenant", $"{b.TenantId}"), ("TenantId", $"{b.TenantId}"), ("userId", b.Workspace.UserId), ("lifetimeMinutes", "100000"), ("role", "Admin")));

            var ids = await IdsAsync(client);
            Assert.Empty(ids.Intersect(await IdsAsync(b.Client)));
            Assert.All(await App.WithDbAsync(db => db.SandboxWorkspaces.AsNoTracking().ToListAsync()), w => Assert.True(w.ExpiresAtUtc <= DateTime.UtcNow.AddMinutes(60)));

            // Nor does a host name: a workspace has none.
            Assert.Equal(HttpStatusCode.NotFound, (await b.CopyOfCookieAsync(Companies, b.Folder)).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await App.Anonymous(b.Folder).GetAsync("/login")).StatusCode);
        }

        // ---- Work in the own workspace ----

        [Fact]
        public async Task Visitor_Can_Use_Every_Write_In_The_Own_Workspace()
        {
            var a = await EnterAsync();
            var b = await EnterAsync();
            var (template, other) = (await SnapshotAsync(App, Demo, DemoTenant.Id), await b.SnapshotAsync());
            await using var circuit = await a.OpenCircuitAsync();
            var refused = new List<string>();

            foreach (var (name, write) in Writes(circuit))
            {
                var target = await a.NewTargetAsync();
                var before = await a.SnapshotAsync();
                var error = await Record.ExceptionAsync(() => write(target));
                if (error is not null || before == await a.SnapshotAsync())
                {
                    refused.Add($"{name}: {error?.Message ?? "nothing changed"}");
                }
            }

            Assert.Empty(refused);
            Assert.Empty(circuit.Js.Errors);
            Assert.Equal(template, await SnapshotAsync(App, Demo, DemoTenant.Id));
            Assert.Equal(other, await b.SnapshotAsync());
        }

        [Fact]
        public async Task Visitor_Can_Upload_Download_Search_And_Filter()
        {
            var a = await EnterAsync();
            await using var circuit = await a.OpenCircuitAsync();
            var company = (await IdsAsync(a.Client))[0];

            await circuit.RaiseAsync<CompanyDetails>("OnUpload", Id(company), null, Upload(size: 1234));
            var file = Assert.Single(await circuit.Services.GetRequiredService<IAttachmentService>().GetForAsync(RelatedToType.Company, company));
            var download = await a.Client.GetAsync($"/attachments/{file.Id}");
            Assert.Equal((HttpStatusCode.OK, 1234, "attachment"), (download.StatusCode, (await download.Content.ReadAsByteArrayAsync()).Length, download.Content.Headers.ContentDisposition!.DispositionType));

            using var found = JsonDocument.Parse(await a.Client.GetStringAsync("/api/search?q=tarnwick"));
            Assert.Equal("Tarnwick Robotics", found.RootElement.GetProperty("companies")[0].GetProperty("title").GetString());
            var mine = await circuit.Services.GetRequiredService<ITaskService>().SearchAsync(new() { Page = 1, PageSize = 50 }, ownerId: Guid.Parse(a.Workspace.UserId));
            Assert.InRange(mine.TotalCount, 1, 15);
        }

        [Fact]
        public async Task Reminders_Reach_Only_The_Own_Visitor_And_Come_Once()
        {
            var a = await EnterAsync();
            var b = await EnterAsync();
            var notifications = App.Services.GetRequiredService<INotificationService>();
            Task<IReadOnlyList<NotificationItem>> InboxAsync(Visitor v) => notifications.GetRecentAsync(new(v.TenantId, v.Workspace.UserId), 100);
            Assert.Equal("Welcome to your demo workspace", Assert.Single(await InboxAsync(a)).Title);

            Assert.True((await a.Client.PostAsJsonAsync("/api/tasks", new { title = "Call back soon", ownerId = a.Workspace.UserId, dueAt = DateTime.UtcNow.AddMinutes(5), relatedTo = 0, priority = 0, status = 0 })).IsSuccessStatusCode);
            var sweep = ActivatorUtilities.CreateInstance<RemindersSweepJob>(App.Services);
            await sweep.Execute(null!);
            var first = await InboxAsync(a);
            await sweep.Execute(null!);

            Assert.Contains(first, n => n.Message.Contains("Call back soon", StringComparison.Ordinal));
            Assert.Equal(first.Select(n => n.Id), (await InboxAsync(a)).Select(n => n.Id));
            Assert.DoesNotContain(await InboxAsync(b), n => n.Message.Contains("Call back soon", StringComparison.Ordinal));

            // Old entries are dropped at 100, but the reminder does not come again because of that.
            for (var n = 0; n < 100; n++)
            {
                await notifications.PublishAsync(a.TenantId, a.Workspace.UserId, "x", $"Filler {n}");
            }

            await sweep.Execute(null!);
            Assert.DoesNotContain(await InboxAsync(a), n => n.Message.Contains("Call back soon", StringComparison.Ordinal));

            await WithServiceAsync(App, s => s.EndAsync(a.TenantId, a.Workspace.UserId));
            await sweep.Execute(null!);
            Assert.Empty(await InboxAsync(a));
        }

        // ---- The boundary ----

        [Fact]
        public async Task Visitor_Cannot_Change_The_Workspace_Of_Another_With_Known_Identifiers()
        {
            var a = await EnterAsync();
            var b = await EnterAsync();
            await using var circuit = await a.OpenCircuitAsync();
            var changed = new List<string>();

            foreach (var (name, write) in Writes(circuit))
            {
                var target = await b.NewTargetAsync();
                var before = await b.SnapshotAsync();
                _ = await Record.ExceptionAsync(() => write(target));
                if (before != await b.SnapshotAsync())
                {
                    changed.Add(name);
                }

                var own = await a.SnapshotAsync();
                if (new[] { target.Company.Id, target.Contact.Id, target.Stage.Id, target.NextStage.Id, target.Deal.Id, target.UserId }.Any(id => own.Contains(id.ToString(), StringComparison.OrdinalIgnoreCase)))
                {
                    changed.Add($"{name}: refers to the other workspace");
                }
            }

            Assert.Empty(changed);
        }

        [Fact]
        public async Task Visitor_Cannot_Read_The_Workspace_Of_Another_With_Known_Identifiers()
        {
            var a = await EnterAsync();
            var b = await EnterAsync();
            var target = await b.NewTargetAsync();
            await using var circuit = await a.OpenCircuitAsync();
            var s = circuit.Services;

            Assert.Equal(HttpStatusCode.OK, (await b.Client.GetAsync($"/attachments/{target.Attachment.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await a.Client.GetAsync($"/attachments/{target.Attachment.Id}")).StatusCode);
            Assert.DoesNotContain("\"Target\"", await a.Client.GetStringAsync("/api/search?q=target"), StringComparison.Ordinal);
            Assert.DoesNotContain(target.Company.Id, await IdsAsync(a.Client));

            await Assert.ThrowsAsync<KeyNotFoundException>(() => s.GetRequiredService<ICompanyService>().GetByIdAsync(target.Company.Id));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => s.GetRequiredService<IContactService>().GetByIdAsync(target.Contact.Id));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => s.GetRequiredService<IDealService>().GetByIdAsync(target.Deal.Id));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => s.GetRequiredService<ITaskService>().GetByIdAsync(target.Task.Id));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => s.GetRequiredService<IActivityService>().GetByIdAsync(target.Activity.Id));
            Assert.Empty(await s.GetRequiredService<IAttachmentService>().GetForAsync(RelatedToType.Company, target.Company.Id));
            await Assert.ThrowsAsync<InvalidOperationException>(() => s.GetRequiredService<IAttachmentService>().OpenReadAsync(target.Attachment.Id));
            Assert.Empty(await s.GetRequiredService<IPipelineService>().GetPipelinesAsync(b.TenantId));
            Assert.DoesNotContain(await s.GetRequiredService<ITenantUserDirectory>().GetUsersAsync(), u => u.Id == b.Workspace.UserId);
        }

        [Fact]
        public async Task Workspaces_And_The_Private_Tenant_Do_Not_Accept_Each_Others_Sign_In()
        {
            var a = await EnterAsync();
            var (alice, _, aliceCookies) = await App.SignInAsync("alpha", Alice);

            Assert.NotEqual(HttpStatusCode.OK, (await a.CopyOfCookieAsync(Companies, "alpha")).StatusCode);
            Assert.NotEqual(HttpStatusCode.OK, (await App.GetWithCookiesAsync(Demo, Companies, aliceCookies)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await alice.GetAsync(Companies)).StatusCode);

            // An instance that lets strangers write has nothing else that can be changed, not even by its administrator.
            Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostAsJsonAsync("/api/companies", new { name = "x" })).StatusCode);

            // The accounts behind a workspace have no password, and nobody can give them one.
            var email = await App.WithDbAsync(db => db.Users.Where(u => u.Id == a.Workspace.UserId).Select(u => u.Email!).SingleAsync());
            foreach (var password in new[] { string.Empty, PostgresApp.AdminPassword, email })
            {
                Assert.False((await App.Anonymous(Demo).PostAsJsonAsync("/api/auth/login", new { userName = email, password })).IsSuccessStatusCode);
            }
        }

        [Fact]
        public async Task Shared_Template_Stays_Read_Only_Next_To_Workspaces()
        {
            var (client, _, cookies) = await App.TryDemoAsync();
            await using var circuit = await TestCircuit.OpenAsync(App, client, cookies);
            var before = await SnapshotAsync(App, Demo, DemoTenant.Id);

            Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/companies", new { name = "x" })).StatusCode);
            await Assert.ThrowsAsync<PermissionDeniedException>(() => circuit.Services.GetRequiredService<ICompanyService>().UpsertAsync(new Company { Name = "x" }));

            Assert.Equal(before, await SnapshotAsync(App, Demo, DemoTenant.Id));
        }

        [Fact]
        public async Task Tokens_Work_Only_For_The_Session_And_Workspace_They_Name()
        {
            var a = await EnterAsync();
            var b = await EnterAsync();
            var session = await App.WithDbAsync(db => db.UserSessions.Where(s => s.TenantId == a.TenantId).Select(s => s.Id).SingleAsync());

            // The application never issues such tokens. Signed by its own key, they show what a copied one could do.
            async Task<HttpStatusCode> CallAsync(string userId, Guid tenantId, string host = Demo)
            {
                await using var scope = App.Services.CreateAsyncScope();
                var token = scope.ServiceProvider.GetRequiredService<ITokenService>().CreateToken(userId, "x", tenantId, SandboxWorkspace.SlugFor(tenantId), ["Admin"], session);
                var client = App.Anonymous(host);
                client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
                return (await client.PostAsJsonAsync("/api/companies", new { name = "By token" })).StatusCode;
            }

            Assert.Equal(HttpStatusCode.OK, await CallAsync(a.Workspace.UserId, a.TenantId));
            Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(a.Workspace.UserId, a.TenantId, "alpha"));
            Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(a.Workspace.UserId, b.TenantId));
            Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(b.Workspace.UserId, b.TenantId));
            Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(a.Workspace.UserId, DemoTenant.Id));

            await ExpireAsync(App, a);
            Assert.Equal(HttpStatusCode.Unauthorized, await CallAsync(a.Workspace.UserId, a.TenantId));
        }

        [Fact]
        public async Task Stored_Or_Presented_Claims_Do_Not_Make_A_Workspace()
        {
            await App.WithUsersAsync(Alice, (users, user) => users.AddClaimAsync(user, new Claim(TenantClaims.SandboxExpires, DateTime.UtcNow.AddHours(1).ToString("O"))));
            var (alice, _, _) = await App.SignInAsync("alpha", Alice);
            await using var scope = App.Services.CreateAsyncScope();
            var sessions = scope.ServiceProvider.GetRequiredService<UserSessionService>();
            var tenant = await App.WithDbAsync(db => db.Tenants.SingleAsync(t => t.Slug == "alpha"));
            var user = await App.WithDbAsync(db => db.Users.SingleAsync(u => u.Email == Alice));
            var presented = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new(ClaimTypes.NameIdentifier, user.Id),
                new(TenantClaims.TenantId, tenant.Id.ToString()),
                new(UserSessionService.SessionClaim, (await sessions.StartAsync(user, tenant.Id)).ToString()),
                new(TenantClaims.SandboxExpires, DateTime.UtcNow.AddHours(1).ToString("O"))
            ], "test"));

            Assert.DoesNotContain((await sessions.ValidateAsync(presented))!.Claims, c => c.Type == TenantClaims.SandboxExpires);
            Assert.Equal(HttpStatusCode.Forbidden, (await alice.PostAsJsonAsync("/api/companies", new { name = "x" })).StatusCode);
        }

        [Fact]
        public async Task A_Workspace_Is_Open_To_Its_Visitor_Only_And_Only_While_Offered()
        {
            var a = await EnterAsync();
            Assert.NotNull(await ValidateAsync(App, a.TenantId, a.Workspace.UserId));
            var colleague = await App.WithDbAsync(db => db.UserClaims.Where(c => c.ClaimType == TenantClaims.TenantId && c.ClaimValue == a.TenantId.ToString() && c.UserId != a.Workspace.UserId).Select(c => c.UserId).FirstAsync());
            Assert.Null(await ValidateAsync(App, a.TenantId, colleague));

            var settings = SandboxDemo.Settings(("Enabled", false));
            await using var off = new PostgresApp(await data.Server.NewDatabaseAsync(), settings);
            var left = await WithServiceAsync(off, s => s.StartAsync("x"));
            Assert.Null(await ValidateAsync(off, left.Tenant!.TenantId, left.Visitor!.Id));

            static async Task<ClaimsPrincipal?> ValidateAsync(PostgresApp app, Guid tenantId, string userId)
            {
                await using var scope = app.Services.CreateAsyncScope();
                var sessions = scope.ServiceProvider.GetRequiredService<UserSessionService>();
                var user = await app.WithDbAsync(db => db.Users.SingleAsync(u => u.Id == userId));
                return await sessions.ValidateAsync(new ClaimsPrincipal(new ClaimsIdentity(
                [
                    new(ClaimTypes.NameIdentifier, userId),
                    new(TenantClaims.TenantId, tenantId.ToString()),
                    new(UserSessionService.SessionClaim, (await sessions.StartAsync(user, tenantId)).ToString())
                ], "test")));
            }
        }

        // ---- The end ----

        [Fact]
        public async Task Expiry_Closes_Requests_Circuits_And_Files_At_Once()
        {
            var a = await EnterAsync();
            var b = await EnterAsync();
            var target = await a.NewTargetAsync();
            await using var circuit = await a.OpenCircuitAsync();
            var companies = circuit.Services.GetRequiredService<ICompanyService>();
            Assert.Equal(target.Company.Id, (await companies.GetByIdAsync(target.Company.Id)).Id);
            Assert.All(await CountOwnRowsAsync(circuit), t => Assert.True(t.Value > 0, t.Key));

            await ExpireAsync(App, a);
            Assert.All(await CountOwnRowsAsync(circuit), t => Assert.True(t.Value == 0, t.Key));

            var page = await a.CopyOfCookieAsync("/deals");
            Assert.Equal("/welcome?r=ended", page.Headers.Location?.OriginalString);
            Assert.Equal(HttpStatusCode.Unauthorized, (await a.CopyOfCookieAsync(Companies)).StatusCode);
            Assert.NotEqual(HttpStatusCode.OK, (await a.CopyOfCookieAsync($"/attachments/{target.Attachment.Id}")).StatusCode);

            // The open page has not been revalidated yet, but it neither reads nor writes any more.
            await Assert.ThrowsAsync<KeyNotFoundException>(() => companies.GetByIdAsync(target.Company.Id));
            await Assert.ThrowsAsync<InvalidOperationException>(() => circuit.Services.GetRequiredService<IAttachmentService>().OpenReadAsync(target.Attachment.Id));
            foreach (var (name, write) in ServiceWrites)
            {
                Assert.True(await Record.ExceptionAsync(() => write(circuit.Services, target)) is PermissionDeniedException or KeyNotFoundException or null, name);
            }

            Assert.Equal(0, await App.WithDbAsync(db => db.AuditEntries.CountAsync(e => e.TenantId == a.TenantId && e.UserId != null)));
            Assert.Equal(HttpStatusCode.OK, (await b.CopyOfCookieAsync(Companies)).StatusCode);
        }

        [Fact]
        public async Task Leaving_Ends_Every_Tab_And_Deletes_Everything()
        {
            var a = await EnterAsync();
            var b = await EnterAsync();
            var target = await a.NewTargetAsync();
            await using var circuit = await a.OpenCircuitAsync();
            var other = await b.SnapshotAsync();

            Assert.Contains("Leave the demo?", await a.Client.GetStringAsync("/logout"), StringComparison.Ordinal);
            await PostgresApp.SignOutAsync(a.Client, "/welcome");

            await AssertGoneAsync(App, a);
            Assert.Equal(HttpStatusCode.Unauthorized, (await a.CopyOfCookieAsync(Companies)).StatusCode);
            await Assert.ThrowsAsync<PermissionDeniedException>(() => circuit.Services.GetRequiredService<ICompanyService>().UpsertAsync(new Company { Name = "After the end" }));
            await AssertGoneAsync(App, a);
            Assert.Equal(other, await b.SnapshotAsync());
        }

        [Fact]
        public async Task Cleanup_Deletes_Only_Finished_Workspaces_And_Can_Be_Repeated()
        {
            var a = await EnterAsync();
            var b = await EnterAsync();
            await a.NewTargetAsync();
            await b.NewTargetAsync();
            var root = App.Services.GetRequiredService<IConfiguration>()["Attachments:UploadsRootPath"]!;
            var orphan = Path.Combine(root, SandboxWorkspace.SlugFor(Guid.NewGuid()));
            string[] foreign = [Path.Combine(root, "alpha"), Path.Combine(root, "sandbox-notes"), Path.Combine(root, $"sandbox-{Guid.NewGuid()}"), Path.Combine(root, Guid.NewGuid().ToString("N"))];
            foreach (var folder in foreign.Append(orphan))
            {
                Directory.CreateDirectory(folder);
                await File.WriteAllTextAsync(Path.Combine(folder, "keep.txt"), "x");
            }

            async Task<string> OthersAsync() => string.Join('\n', await b.SnapshotAsync(), await SnapshotAsync(App, Demo, DemoTenant.Id), await App.WithDbAsync(async db =>
                $"{await db.Tenants.CountAsync(t => t.Id != a.TenantId)} {await db.Users.CountAsync(u => !u.Email!.Contains(a.TenantId.ToString("N")))}"));
            await ExpireAsync(App, a);
            var others = await OthersAsync();

            await WithServiceAsync(App, s => s.CleanUpAsync(everything: false));
            await AssertGoneAsync(App, a);
            await WithServiceAsync(App, s => s.CleanUpAsync(everything: false));

            Assert.Equal(others, await OthersAsync());
            Assert.False(Directory.Exists(orphan));
            Assert.All(foreign, folder => Assert.True(File.Exists(Path.Combine(folder, "keep.txt"))));
            Assert.Equal(HttpStatusCode.OK, (await b.CopyOfCookieAsync(Companies)).StatusCode);
        }

        [Fact]
        public async Task Cleanup_Continues_After_An_Error_In_The_File_System()
        {
            var a = await EnterAsync();
            await ExpireAsync(App, a);
            await CleanUpAsync(new BrokenStorage(null));
            await AssertGoneAsync(App, a);

            string[] orphans = [SandboxWorkspace.SlugFor(Guid.NewGuid()), SandboxWorkspace.SlugFor(Guid.NewGuid())];
            var storage = new BrokenStorage(orphans);
            await CleanUpAsync(storage);
            Assert.Equal([orphans[1]], storage.Deleted);

            async Task CleanUpAsync(IFileStorage files)
            {
                await using var scope = App.Services.CreateAsyncScope();
                await ActivatorUtilities.CreateInstance<SandboxWorkspaceService>(scope.ServiceProvider, files).CleanUpAsync(everything: false);
            }
        }

        /// <summary>Cleanup deletes accounts by their claim; a real account with that claim is still a real account.</summary>
        [Fact]
        public async Task Cleanup_Deletes_Only_Accounts_Of_The_Demo()
        {
            var a = await EnterAsync();
            var real = new IdentityUser { UserName = $"real.{Guid.NewGuid():N}@example.org", Email = "real@example.org" };
            await App.WithDbAsync(db =>
            {
                db.Users.Add(real);
                db.UserClaims.Add(new IdentityUserClaim<string> { UserId = real.Id, ClaimType = TenantClaims.TenantId, ClaimValue = a.TenantId.ToString() });
                return db.SaveChangesAsync();
            });

            await WithServiceAsync(App, s => s.EndAsync(a.TenantId, a.Workspace.UserId));

            Assert.False(await App.WithDbAsync(db => db.Tenants.AnyAsync(t => t.Id == a.TenantId)));
            Assert.Equal(1, await App.WithDbAsync(db => db.Users.Where(u => u.Id == real.Id).ExecuteDeleteAsync()));
        }

        /// <summary>The first check passes, then the time runs out while the change waits for its turn.</summary>
        [Fact]
        public async Task A_Change_That_Waited_Past_The_End_Is_Refused()
        {
            var a = await EnterAsync();
            await using var scope = App.Services.CreateAsyncScope();
            await using var db = scope.ServiceProvider.SystemDb();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"SandboxWorkspaces\" WHERE \"TenantId\" = {a.TenantId} FOR UPDATE");
            var waiting = a.Client.PostAsJsonAsync("/api/companies", new { name = "Too late" });
            for (var i = 0; i < 200 && await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync() == 0; i++)
            {
                await Task.Delay(50);
            }

            Assert.False(waiting.IsCompleted);
            await db.SandboxWorkspaces.Where(w => w.TenantId == a.TenantId).ExecuteUpdateAsync(s => s.SetProperty(w => w.ExpiresAtUtc, DateTime.UtcNow.AddSeconds(-1)));
            await transaction.CommitAsync();

            Assert.False((await waiting).IsSuccessStatusCode);
            Assert.False(await App.WithDbAsync(db => db.Companies.IgnoreQueryFilters().AnyAsync(c => c.Name == "Too late")));
        }

        /// <summary>Even a marker that got into the wrong place does not make cleanup delete a real tenant.</summary>
        [Fact]
        public async Task Cleanup_Never_Deletes_The_Template_Or_A_Private_Tenant()
        {
            var alpha = await App.WithDbAsync(db => db.Tenants.Where(t => t.Slug == "alpha").Select(t => t.Id).SingleAsync());
            await AddMarkerAsync(alpha);
            await AddMarkerAsync(DemoTenant.Id);
            var before = (await SnapshotAsync(App, Demo, DemoTenant.Id), await App.WithDbAsync(db => db.Users.CountAsync(u => u.Email == Alice || u.Email!.EndsWith("@demo.example"))));
            try
            {
                await WithServiceAsync(App, s => s.CleanUpAsync(everything: false));

                Assert.Equal(before, (await SnapshotAsync(App, Demo, DemoTenant.Id), await App.WithDbAsync(db => db.Users.CountAsync(u => u.Email == Alice || u.Email!.EndsWith("@demo.example")))));
                Assert.Equal(2, await App.WithDbAsync(db => db.Tenants.CountAsync(t => t.Id == alpha || t.Id == DemoTenant.Id)));
            }
            finally
            {
                await App.WithDbAsync(db => db.SandboxWorkspaces.Where(w => w.TenantId == alpha || w.TenantId == DemoTenant.Id).ExecuteDeleteAsync());
            }

            Task AddMarkerAsync(Guid tenant) => App.WithDbAsync(db =>
            {
                db.SandboxWorkspaces.Add(new SandboxWorkspace { TenantId = tenant, UserId = "x", ClientKey = "x", ExpiresAtUtc = DateTime.UtcNow.AddHours(-1) });
                return db.SaveChangesAsync();
            });
        }

        [Fact]
        public async Task Changes_That_Race_With_The_End_Leave_Nothing_Behind()
        {
            for (var round = 0; round < 5; round++)
            {
                var a = await EnterAsync();
                await using var circuit = await a.OpenCircuitAsync();
                var company = (await IdsAsync(a.Client))[0];
                var saved = 0;
                var errors = new ConcurrentBag<Exception>();
                var writers = Enumerable.Range(0, 6).Select(n => Task.Run(async () =>
                {
                    try
                    {
                        while (true)
                        {
                            if (n < 5)
                            {
                                await circuit.Services.GetRequiredService<ICompanyService>().UpsertAsync(new Company { Name = "Racing" });
                            }
                            else
                            {
                                await circuit.Services.GetRequiredService<IAttachmentService>().UploadAsync(new MemoryStream(new byte[100]), "r.txt", "text/plain", RelatedToType.Company, company);
                            }

                            Interlocked.Increment(ref saved);
                        }
                    }
                    catch (Exception ex)
                    {
                        errors.Add(ex);
                    }
                })).ToArray();

                await Task.Delay(150);
                await WithServiceAsync(App, s => s.EndAsync(a.TenantId, a.Workspace.UserId));
                await Task.WhenAll(writers);

                // The first upload after the end may find its folder or its company gone before it is refused.
                Assert.True(saved > 0);
                Assert.All(errors, ex => Assert.True(ex is PermissionDeniedException or SandboxLimitException or IOException or TenantIsolationException, ex.ToString()));
                await WithServiceAsync(App, s => s.CleanUpAsync(everything: false));
                await AssertGoneAsync(App, a);
            }
        }

        [Fact]
        public async Task Restart_Keeps_Open_Workspaces_And_Switching_Off_Deletes_All()
        {
            var database = await data.Server.NewDatabaseAsync();
            var uploads = Path.Combine(Path.GetTempPath(), "blazorcrm-tests", Guid.NewGuid().ToString("N"));
            var key = Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48));
            Dictionary<string, string?> Settings(bool enabled) => new(SandboxDemo.Settings(("Enabled", enabled))) { ["Attachments:UploadsRootPath"] = uploads, ["Jwt:Key"] = key };
            Visitor open, expired;
            await using (var app = new PostgresApp(database, Settings(true)))
            {
                (open, expired) = (await EnterAsync(app), await EnterAsync(app));
                await open.NewTargetAsync();
                await expired.NewTargetAsync();
                await ExpireAsync(app, expired);
            }

            await using (var restarted = new PostgresApp(database, Settings(true)))
            {
                await AssertGoneAsync(restarted, expired);
                Assert.Equal(HttpStatusCode.OK, (await restarted.GetWithCookiesAsync(Demo, Companies, open.Cookies)).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await restarted.GetWithCookiesAsync(Demo, Companies, expired.Cookies)).StatusCode);
            }

            await using var off = new PostgresApp(database, Settings(false));
            await AssertGoneAsync(off, open);
            Assert.Equal(HttpStatusCode.Unauthorized, (await off.GetWithCookiesAsync(Demo, Companies, open.Cookies)).StatusCode);
            Assert.Equal((2, 5, 0), await off.WithDbAsync(async db => (await db.Tenants.CountAsync(), await db.Users.CountAsync(), await db.SandboxWorkspaces.CountAsync())));
        }

        // ---- Limits ----

        [Fact]
        public async Task Simultaneous_Visitors_Cannot_Exceed_The_Number_Of_Workspaces()
        {
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), SandboxDemo.Settings(("MaxWorkspaces", 4), ("MaxWorkspacesPerAddress", 2)));
            _ = app.Services; // starts the application before the visitors arrive

            Assert.Equal((2, 4), Count(await StartManyAsync(6, _ => "one address"), SandboxRefusal.TooManyForAddress));
            Assert.Equal((2, 6), Count(await StartManyAsync(8, n => $"address {n}"), SandboxRefusal.Full));
            Assert.Equal(4, await app.WithDbAsync(db => db.SandboxWorkspaces.CountAsync()));
            Assert.Equal(6, await app.WithDbAsync(db => db.Tenants.CountAsync()));
            var client = app.Anonymous(Demo);
            Assert.Equal("/welcome?r=full", await PostAsync(client, "/auth/sandbox"));

            // The read-only tour is still there, and an expired workspace makes room without waiting for the next cleanup.
            Assert.Equal("/", await PostAsync(app.Anonymous(Demo), "/auth/demo"));
            await app.WithDbAsync(db => db.SandboxWorkspaces.Take(1).ExecuteUpdateAsync(s => s.SetProperty(w => w.ExpiresAtUtc, DateTime.UtcNow.AddMinutes(-1))));
            Assert.Equal("/", await PostAsync(client, "/auth/sandbox"));
            Assert.Equal(4, await app.WithDbAsync(db => db.SandboxWorkspaces.CountAsync()));

            Task<SandboxStart[]> StartManyAsync(int count, Func<int, string> address)
                => Task.WhenAll(Enumerable.Range(0, count).Select(n => Task.Run(() => WithServiceAsync(app, s => s.StartAsync(address(n))))));

            static (int Started, int Refused) Count(SandboxStart[] results, SandboxRefusal refusal)
                => (results.Count(r => r.Succeeded), results.Count(r => r.Refusal == refusal));
        }

        [Fact]
        public async Task Starting_Workspaces_Is_Limited_Per_Address()
        {
            var settings = SandboxDemo.Settings();
            settings["RateLimiting:SandboxPermitLimit"] = "2";
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), settings);
            var client = app.Anonymous(Demo);

            Assert.Equal("/", await PostAsync(client, "/auth/sandbox"));
            Assert.Equal("/", await PostAsync(client, "/auth/sandbox", ("fresh", "1")));
            Assert.Equal("/welcome?r=wait", await PostAsync(client, "/auth/sandbox", ("fresh", "1")));

            // Replacing a workspace needs no second place, and a refusal does not cost the visitor the old one.
            await using var full = new PostgresApp(await data.Server.NewDatabaseAsync(), SandboxDemo.Settings(("MaxWorkspaces", 2), ("MaxWorkspacesPerAddress", 1)));
            var first = await EnterAsync(full);
            var filler = await WithServiceAsync(full, s => s.StartAsync("another address"));
            Assert.Equal("/", await PostAsync(first.Client, "/auth/sandbox", ("fresh", "1")));
            await AssertGoneAsync(full, first);
            var kept = await full.WithDbAsync(db => db.SandboxWorkspaces.AsNoTracking().SingleAsync(w => w.TenantId != filler.Tenant!.TenantId));
            await full.WithDbAsync(db => { db.SandboxWorkspaces.Add(new SandboxWorkspace { TenantId = Guid.NewGuid(), UserId = "x", ClientKey = "x", ExpiresAtUtc = DateTime.UtcNow.AddHours(1) }); return db.SaveChangesAsync(); });
            Assert.Equal("/welcome?r=full", await PostAsync(first.Client, "/auth/sandbox", ("fresh", "1")));
            Assert.Equal(14, (await IdsAsync(first.Client)).Count);
            Assert.Null((await full.WithDbAsync(db => db.SandboxWorkspaces.AsNoTracking().SingleAsync(w => w.TenantId == kept.TenantId))).EndedAtUtc);

            // Nobody can give up the workspace of somebody else to make room.
            await full.WithDbAsync(db => db.SandboxWorkspaces.Where(w => w.UserId == "x").ExecuteDeleteAsync());
            Assert.Equal(SandboxRefusal.Full, (await WithServiceAsync(full, s => s.StartAsync("x", (kept.TenantId, "somebody else")))).Refusal);

            // The refused wish did not cost the visitor the open workspace, and others are not affected.
            Assert.Equal(14, (await IdsAsync(client)).Count);
            Assert.NotEqual(HttpStatusCode.Redirect, (await app.SendFromAsync("198.51.100.9", $"https://{Demo}.{PostgresApp.BaseDomain}/auth/sandbox", new { })).StatusCode);
        }

        [Fact]
        public async Task A_Refused_Deletion_Keeps_The_Record_And_Its_File()
        {
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), SandboxDemo.Settings(("MaxChanges", 10)));
            var a = await EnterAsync(app);
            await using var circuit = await a.OpenCircuitAsync();
            var files = circuit.Services.GetRequiredService<IAttachmentService>();
            var records = await app.WithDbAsync(async db => new (string Kind, RelatedToType Type, Guid Id)[]
            {
                ("companies", RelatedToType.Company, await db.Companies.IgnoreQueryFilters().Where(r => r.TenantId == a.TenantId).Select(r => r.Id).FirstAsync()),
                ("contacts", RelatedToType.Contact, await db.Contacts.IgnoreQueryFilters().Where(r => r.TenantId == a.TenantId).Select(r => r.Id).FirstAsync()),
                ("deals", RelatedToType.Deal, await db.Deals.IgnoreQueryFilters().Where(r => r.TenantId == a.TenantId).Select(r => r.Id).FirstAsync())
            });
            Task<int> SetChangesAsync(int used) => app.WithDbAsync(db => db.SandboxWorkspaces.ExecuteUpdateAsync(w => w.SetProperty(x => x.ChangeCount, used)));

            foreach (var (kind, type, id) in records)
            {
                await SetChangesAsync(0);
                var file = await files.UploadAsync(new MemoryStream(new byte[7]), "x.txt", "text/plain", type, id);
                await SetChangesAsync(9); // one change is left; the record and its file need two
                var before = await a.SnapshotAsync();

                Assert.Equal(HttpStatusCode.Conflict, (await a.Client.DeleteAsync($"/api/{kind}/{id}")).StatusCode);

                Assert.Equal(before, await a.SnapshotAsync());
                await using var content = await files.OpenReadAsync(file.Id);
                Assert.Equal(7, content.Length);
            }
        }

        [Fact]
        public async Task Limits_Of_A_Workspace_Are_Exact_And_Explained()
        {
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), SandboxDemo.Settings(("MaxRecords", 150), ("MaxChanges", 60), ("MaxFiles", 3), ("MaxFileBytes", 2048), ("MaxTotalFileBytes", 5000)));
            var a = await EnterAsync(app);
            await using var circuit = await a.OpenCircuitAsync();
            var ids = await IdsAsync(a.Client);
            var files = circuit.Services.GetRequiredService<IAttachmentService>();
            Task<Attachment> StoreAsync(int size) => files.UploadAsync(new MemoryStream(new byte[size]), "x.txt", "text/plain", RelatedToType.Company, ids[0]);

            // Files: each one, their number and their total size
            await circuit.RaiseAsync<CompanyDetails>("OnUpload", Id(ids[0]), null, Upload(size: 3000));
            Assert.Contains("size limit", Assert.Single(circuit.Js.Errors), StringComparison.Ordinal);
            await StoreAsync(2000);
            var second = await StoreAsync(2000);
            Assert.Equal(413, (await Assert.ThrowsAsync<AttachmentStorageException>(() => StoreAsync(1500))).StatusCode);
            await StoreAsync(1000);
            Assert.Contains("3 files", (await Assert.ThrowsAsync<SandboxLimitException>(() => StoreAsync(1))).Message, StringComparison.Ordinal);
            await circuit.RaiseAsync<CompanyDetails>("OnUpload", Id(ids[0]), null, Upload());
            Assert.Contains("3 files", circuit.Js.Errors[^1], StringComparison.Ordinal);
            Assert.Equal(3, FilesOf(app, a).Length);
            Assert.True(await files.DeleteAsync(second.Id));

            // One upload at a time
            var slow = new SlowStream();
            var first = files.UploadAsync(slow, "slow.txt", "text/plain", RelatedToType.Company, ids[0]);
            await slow.Started.Task;
            Assert.Contains("one upload at a time", (await Assert.ThrowsAsync<SandboxLimitException>(() => StoreAsync(1))).Message, StringComparison.Ordinal);
            slow.Finish.SetResult();
            await first;

            // Text without a limit of its own
            var longText = await a.Client.PostAsJsonAsync("/api/companies", new { name = "x", tags = new[] { new string('x', 2001) } });
            Assert.Equal(HttpStatusCode.Conflict, longText.StatusCode);
            Assert.Contains("2000 characters", await longText.Content.ReadAsStringAsync(), StringComparison.Ordinal);

            // Records, also when requests arrive together: 118 of the sample data and 3 files leave room for 29.
            var results = new List<HttpResponseMessage>();
            for (var round = 0; round < 5; round++)
            {
                results.AddRange(await Task.WhenAll(Enumerable.Range(0, 8).Select(n => a.Client.PostAsJsonAsync("/api/companies", new { name = $"Extra {n}" }))));
            }

            Assert.Equal((29, 11), (results.Count(r => r.StatusCode == HttpStatusCode.OK), results.Count(r => r.StatusCode == HttpStatusCode.Conflict)));
            Assert.Contains("150 records", await results.First(r => r.StatusCode == HttpStatusCode.Conflict).Content.ReadAsStringAsync(), StringComparison.Ordinal);

            // A full workspace still allows deleting, until the number of changes is used up as well.
            var statuses = new List<HttpStatusCode>();
            foreach (var id in (await IdsAsync(a.Client)).Take(30))
            {
                statuses.Add((await a.Client.DeleteAsync($"/api/companies/{id}")).StatusCode);
            }

            Assert.Equal(HttpStatusCode.OK, statuses[0]);
            Assert.Equal(HttpStatusCode.Conflict, statuses[^1]);
            Assert.Equal(60, await app.WithDbAsync(db => db.SandboxWorkspaces.Select(w => w.ChangeCount).SingleAsync()));
            Assert.Equal(60, await app.WithDbAsync(db => db.AuditEntries.CountAsync(e => e.TenantId == a.TenantId)));
        }

        [Fact]
        public async Task One_Visitor_Cannot_Take_The_Database_Connections_Of_All()
        {
            var a = await EnterAsync();
            var b = await EnterAsync();
            await using var scope = App.Services.CreateAsyncScope();
            await using var db = scope.ServiceProvider.SystemDb();
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlAsync($"SELECT 1 FROM \"SandboxWorkspaces\" WHERE \"TenantId\" = {a.TenantId} FOR UPDATE");

            var requests = Enumerable.Range(0, 12).Select(n => a.Client.PostAsJsonAsync("/api/companies", new { name = $"Waiting {n}" })).ToList();
            for (var refused = 0; refused < 4; refused++)
            {
                var response = await await Task.WhenAny(requests).WaitAsync(TimeSpan.FromSeconds(20));
                Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
                requests.RemoveAll(r => r.IsCompleted && r.Result == response);
            }

            Assert.All(requests, r => Assert.False(r.IsCompleted));

            // Eight changes wait, but only one of them has a connection.
            Assert.Equal(1, await db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync());
            Assert.Equal(HttpStatusCode.OK, (await b.Client.PostAsJsonAsync("/api/companies", new { name = "Not affected" })).StatusCode);

            await transaction.CommitAsync();
            Assert.All(await Task.WhenAll(requests), r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
        }

        // ---- Helpers ----

        private Task<Visitor> EnterAsync() => EnterAsync(App);

        private static async Task<Visitor> EnterAsync(PostgresApp app)
        {
            var (client, _, cookies) = await app.TrySandboxAsync();
            await using var circuit = await TestCircuit.OpenAsync(app, client, cookies);
            var tenantId = circuit.Services.GetRequiredService<ITenantProvider>().TenantId;
            return new Visitor(app, client, cookies, await app.WithDbAsync(db => db.SandboxWorkspaces.AsNoTracking().SingleAsync(w => w.TenantId == tenantId)));
        }

        /// <summary>Every known way to change data: services, component handlers and API endpoints.</summary>
        private static IEnumerable<(string Name, Func<Target, Task> Write)> Writes(TestCircuit circuit)
            => ServiceWrites.Select(w => (w.Key, (Func<Target, Task>)(t => w.Value(circuit.Services, t))))
                .Concat(ComponentWrites.Select(w => (w.Key, (Func<Target, Task>)(t => w.Value(circuit, t)))))
                .Concat(ApiWrites.Select(w => (w.Key, (Func<Target, Task>)(t => w.Value(circuit.Client, t)))));

        private static async Task<FormUrlEncodedContent> FormAsync(HttpClient client, string page, params (string Name, string Value)[] fields)
        {
            var token = Regex.Match(await client.GetStringAsync(page), "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            return new FormUrlEncodedContent(fields.Append(("__RequestVerificationToken", token)).Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)));
        }

        /// <summary>Submits a form of the landing page and returns where it leads.</summary>
        private static async Task<string?> PostAsync(HttpClient client, string action, params (string Name, string Value)[] fields)
        {
            var response = await client.PostAsync(action, await FormAsync(client, "/welcome", fields));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            return response.Headers.Location?.OriginalString;
        }

        private static async Task<List<Guid>> IdsAsync(HttpClient client)
        {
            using var json = JsonDocument.Parse(await client.GetStringAsync(Companies));
            return json.RootElement.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();
        }

        private static Task ExpireAsync(PostgresApp app, Visitor visitor)
            => app.WithDbAsync(db => db.SandboxWorkspaces.Where(w => w.TenantId == visitor.TenantId).ExecuteUpdateAsync(s => s.SetProperty(w => w.ExpiresAtUtc, DateTime.UtcNow.AddSeconds(-1))));

        private static async Task<T> WithServiceAsync<T>(PostgresApp app, Func<SandboxWorkspaceService, Task<T>> action)
        {
            await using var scope = app.Services.CreateAsyncScope();
            return await action(scope.ServiceProvider.GetRequiredService<SandboxWorkspaceService>());
        }

        private static Task WithServiceAsync(PostgresApp app, Func<SandboxWorkspaceService, Task> action)
            => WithServiceAsync(app, async s =>
            {
                await action(s);
                return 0;
            });

        private static string[] FilesOf(PostgresApp app, Visitor visitor)
        {
            var folder = Path.Combine(app.Services.GetRequiredService<IConfiguration>()["Attachments:UploadsRootPath"]!, visitor.Folder);
            return Directory.Exists(folder) ? Directory.GetFiles(folder, "*", SearchOption.AllDirectories) : [];
        }

        /// <summary>No table and no folder knows the workspace any more.</summary>
        private static async Task AssertGoneAsync(PostgresApp app, Visitor visitor)
        {
            Assert.Empty(FilesOf(app, visitor));
            var tables = await app.WithDbAsync(async db =>
            {
                var left = new List<string>();
                foreach (var entity in db.Model.GetEntityTypes().Where(e => e.GetTableName() is not null))
                {
                    // Every column of every table, as text: this also covers tables that are added later.
                    var count = await db.Database.SqlQueryRaw<int>($"SELECT count(*)::int AS \"Value\" FROM \"{entity.GetTableName()}\" t WHERE t::text ILIKE {{0}} OR t::text ILIKE {{1}} OR t::text ILIKE {{2}}",
                        $"%{visitor.TenantId}%", $"%{visitor.TenantId:N}%", $"%{visitor.Workspace.UserId}%").SingleAsync();
                    if (count > 0)
                    {
                        left.Add($"{entity.GetTableName()}: {count}");
                    }
                }

                return left;
            });
            Assert.Empty(tables);
        }

        /// <summary>The rows of every kind of tenant data that an open page can still read.</summary>
        private static async Task<Dictionary<string, int>> CountOwnRowsAsync(TestCircuit circuit)
        {
            var db = circuit.Services.GetRequiredService<CrmDbContext>();
            return new()
            {
                ["companies"] = await db.Companies.CountAsync(),
                ["contacts"] = await db.Contacts.CountAsync(),
                ["deals"] = await db.Deals.CountAsync(),
                ["activities"] = await db.Activities.CountAsync(),
                ["tasks"] = await db.Tasks.CountAsync(),
                ["pipelines"] = await db.Pipelines.CountAsync(),
                ["stages"] = await db.Stages.CountAsync(),
                ["attachments"] = await db.Attachments.CountAsync()
            };
        }

        /// <summary>Cannot list its folders, or cannot delete the first of them.</summary>
        private sealed class BrokenStorage(string[]? folders) : IFileStorage
        {
            public List<string> Deleted { get; } = [];

            public IReadOnlyList<string> GetFolders() => folders ?? throw new UnauthorizedAccessException();

            public Task DeleteFolderAsync(string tenantSlug, CancellationToken ct)
            {
                if (tenantSlug == folders?[0])
                {
                    throw new IOException("in use");
                }

                Deleted.Add(tenantSlug);
                return Task.CompletedTask;
            }

            public Task<string> SaveAsync(Stream content, string fileName, string contentType, Guid tenantId, string tenantSlug, CancellationToken ct, long? maxBytes = null) => throw new NotSupportedException();

            public Task<Stream> OpenReadAsync(string path, CancellationToken ct) => throw new NotSupportedException();

            public Task DeleteAsync(string path, CancellationToken ct) => throw new NotSupportedException();
        }

        /// <summary>An upload that stays unfinished until the test says so.</summary>
        private sealed class SlowStream : MemoryStream
        {
            public SlowStream() : base(Encoding.UTF8.GetBytes("slow"))
            {
            }

            public TaskCompletionSource Started { get; } = new();

            public TaskCompletionSource Finish { get; } = new();

            public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
            {
                Started.TrySetResult();
                await Finish.Task;
                return await base.ReadAsync(buffer, cancellationToken);
            }
        }
    }
}
