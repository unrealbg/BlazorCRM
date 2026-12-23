namespace Crm.Web.Tests.Postgres
{
    using System.Collections.Concurrent;
    using System.Net;
    using System.Net.Http.Json;
    using System.Text;
    using System.Text.Json;
    using Crm.Application.Common.Multitenancy;
    using Crm.Application.Files;
    using Crm.Application.Services;
    using Crm.Contracts.Auth;
    using Crm.Domain.Entities;
    using Crm.Domain.Enums;
    using Crm.Infrastructure.Jobs;
    using Microsoft.AspNetCore.Http.Connections;
    using Microsoft.AspNetCore.SignalR.Client;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;
    using static TwoTenants;

    /// <summary>End-to-end checks against the deployed configuration, two tenants and a real PostgreSQL.</summary>
    [Collection(PostgresCollection.Name)]
    public class TenantIsolationTests(TwoTenants data)
    {
        private const string CompaniesUrl = "/api/companies?page=1&pageSize=50";

        private PostgresApp App => data.App;

        // ---- Pages and reads ----

        [Theory]
        [InlineData("/")]
        [InlineData("/companies")]
        [InlineData("/contacts")]
        [InlineData("/deals")]
        [InlineData("/tasks")]
        [InlineData("/activities")]
        [InlineData("/settings")]
        [InlineData("/companies/{company}")]
        [InlineData("/deals/{deal}")]
        public async Task Anonymous_Visitor_Is_Sent_To_Login(string path)
        {
            path = path.Replace("{company}", data.Alpha.Company.Id.ToString()).Replace("{deal}", data.Alpha.Deal.Id.ToString());

            var response = await App.Anonymous("alpha").GetAsync(path);

            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/login", response.Headers.Location!.IsAbsoluteUri ? response.Headers.Location.AbsolutePath : response.Headers.Location.OriginalString.Split('?')[0]);
            Assert.DoesNotContain("Alpha Company", await response.Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task Pages_Show_Only_The_Own_Tenant()
        {
            var (alice, _, _) = await App.SignInAsync("alpha", Alice);

            var list = await alice.GetStringAsync("/companies");
            var foreign = await alice.GetStringAsync($"/companies/{data.Beta.Company.Id}");

            Assert.Contains("Alpha Company", list);
            Assert.DoesNotContain("Beta Company", list);
            Assert.DoesNotContain("Beta Company", foreign);
        }

        [Fact]
        public async Task Own_Detail_Pages_Load_Every_Time()
        {
            var (alice, _, _) = await App.SignInAsync("alpha", Alice);

            foreach (var (path, text) in new[]
            {
                ($"/companies/{data.Alpha.Company.Id}", data.Alpha.Company.Name),
                ($"/contacts/{data.Alpha.Contact.Id}", data.Alpha.Contact.LastName),
                ($"/deals/{data.Alpha.Deal.Id}", data.Alpha.Deal.Title)
            })
            {
                // The page loads several lists in parallel, so a conflict between them does not show every time.
                for (var i = 0; i < 5; i++)
                {
                    var response = await alice.GetAsync(path);
                    Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {response.StatusCode}");
                    Assert.Contains(text, await response.Content.ReadAsStringAsync());
                }
            }
        }

        [Fact]
        public async Task Owner_Lists_Do_Not_Reveal_Users_Of_Other_Tenants()
        {
            var (alice, _, _) = await App.SignInAsync("alpha", Alice);

            var html = await alice.GetStringAsync("/tasks");

            Assert.Contains(Amy, html);
            Assert.DoesNotContain(Bob, html);
        }

        [Fact]
        public async Task Search_Returns_Only_The_Own_Tenant()
        {
            var alice = await App.WithTokenAsync("alpha", Alice);

            Assert.Contains("Alpha Company", await alice.GetStringAsync("/api/search?q=alpha"));
            Assert.DoesNotContain("Beta", await alice.GetStringAsync("/api/search?q=beta"));
        }

        // ---- Credentials of another tenant ----

        [Fact]
        public async Task Token_Is_Rejected_By_Another_Tenant()
        {
            var client = await App.WithTokenAsync("beta", Alice, issuedBy: "alpha");

            var companies = await client.GetAsync(CompaniesUrl);
            var search = await client.GetAsync("/api/search?q=beta");

            Assert.Equal(HttpStatusCode.Unauthorized, companies.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, search.StatusCode);
        }

        [Fact]
        public async Task Session_Cookie_Is_Rejected_By_Another_Tenant()
        {
            var (_, _, cookies) = await App.SignInAsync("alpha", Alice);
            Assert.NotEmpty(cookies);

            Task<HttpResponseMessage> Get(string tenant, string path) => App.GetWithCookiesAsync(tenant, path, cookies);

            Assert.Equal(HttpStatusCode.OK, (await Get("alpha", "/companies")).StatusCode);

            var page = await Get("beta", "/companies");
            Assert.Equal(HttpStatusCode.Redirect, page.StatusCode);
            Assert.DoesNotContain("Beta Company", await page.Content.ReadAsStringAsync());
            Assert.DoesNotContain("Beta Company", await (await Get("beta", CompaniesUrl)).Content.ReadAsStringAsync());
        }

        [Fact]
        public async Task Account_With_Two_Tenants_Is_Refused_Everywhere()
        {
            var email = $"dan-{Guid.NewGuid():N}@alpha.test";
            await App.AddUserAsync(email, "Admin", data.Alpha.Tenant);
            var client = await App.WithTokenAsync("alpha", email);
            var (_, _, cookies) = await App.SignInAsync("alpha", email);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(CompaniesUrl)).StatusCode);

            // Roles are not stored per tenant: a second membership would make this alpha admin an admin of beta.
            await App.WithUsersAsync(email, (users, user) => users.AddClaimAsync(user, new System.Security.Claims.Claim("tenant", data.Beta.Tenant.Id.ToString())));

            Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync(CompaniesUrl)).StatusCode);
            Assert.Equal(HttpStatusCode.Redirect, (await App.GetWithCookiesAsync("alpha", "/companies", cookies)).StatusCode);
            foreach (var tenant in new[] { "alpha", "beta" })
            {
                var login = await App.Anonymous(tenant).PostAsJsonAsync("/api/auth/login", new LoginRequest(email, PostgresApp.AdminPassword));
                Assert.Equal(HttpStatusCode.Forbidden, login.StatusCode);
            }
        }

        // ---- Writes ----

        [Fact]
        public async Task Update_And_Delete_Cannot_Reach_Another_Tenant()
        {
            var alice = await App.WithTokenAsync("alpha", Alice);
            var target = data.Beta.Company.Id;

            var update = await alice.PutAsJsonAsync($"/api/companies/{target}", new { id = target, name = "Hijacked", industry = "x", tags = Array.Empty<string>() });
            var delete = await alice.DeleteAsync($"/api/companies/{target}");

            Assert.Equal(HttpStatusCode.NotFound, update.StatusCode);
            Assert.NotEqual("true", await delete.Content.ReadAsStringAsync());
            var stored = await App.WithDbAsync(db => db.Companies.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == target));
            Assert.Equal("Beta Company", stored.Name);
            Assert.Equal(data.Beta.Tenant.Id, stored.TenantId);
        }

        [Fact]
        public async Task Update_Keeps_The_Record_In_Its_Tenant()
        {
            var alice = await App.WithTokenAsync("alpha", Alice);
            var created = await alice.PostAsJsonAsync("/api/companies", new { name = "Before", industry = "x", tags = Array.Empty<string>() });
            var id = await created.Content.ReadFromJsonAsync<Guid>();

            var update = await alice.PutAsJsonAsync($"/api/companies/{id}", new { id, name = "After", industry = "x", tags = Array.Empty<string>() });

            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            var stored = await App.WithDbAsync(db => db.Companies.IgnoreQueryFilters().AsNoTracking().SingleAsync(c => c.Id == id));
            Assert.Equal(("After", data.Alpha.Tenant.Id), (stored.Name, stored.TenantId));
        }

        [Fact]
        public async Task Links_To_Records_Of_Another_Tenant_Are_Rejected()
        {
            var alice = await App.WithTokenAsync("alpha", Alice);
            var (alpha, beta) = (data.Alpha, data.Beta);
            object Contact(Guid company) => new { firstName = "Link", lastName = "Test", email = (string?)null, phone = (string?)null, position = (string?)null, companyId = company, tags = Array.Empty<string>() };
            object Deal(Guid stage, Guid? owner, Guid? company, Guid? contact) => new { title = "Link", amount = 1, currency = "EUR", probability = 10, stageId = stage, ownerId = owner, companyId = company, contactId = contact, closeDate = (DateTime?)null };
            object Task(Guid? owner, Guid? related) => new { title = "Link", dueAt = (DateTime?)null, ownerId = owner, relatedTo = (int)RelatedToType.Company, relatedId = related, priority = 0, status = 0 };
            object Activity(Guid related) => new { type = 0, relatedTo = (int)RelatedToType.Company, relatedId = related, dueAt = (DateTime?)null, status = 0, notes = "Link" };

            var rejected = new (string Case, string Path, object Body)[]
            {
                ("contact company", "/api/contacts", Contact(beta.Company.Id)),
                ("deal stage", "/api/deals", Deal(beta.Stage.Id, null, null, null)),
                ("deal owner", "/api/deals", Deal(alpha.Stage.Id, beta.AdminId, null, null)),
                ("deal company", "/api/deals", Deal(alpha.Stage.Id, null, beta.Company.Id, null)),
                ("deal contact", "/api/deals", Deal(alpha.Stage.Id, null, null, beta.Contact.Id)),
                ("task owner", "/api/tasks", Task(beta.AdminId, null)),
                ("task related", "/api/tasks", Task(null, beta.Company.Id)),
                ("activity related", "/api/activities", Activity(beta.Company.Id))
            };
            var failures = new List<string>();
            foreach (var (name, path, body) in rejected)
            {
                var status = (await alice.PostAsJsonAsync(path, body)).StatusCode;
                if (status != HttpStatusCode.BadRequest)
                {
                    failures.Add($"{name}: {(int)status}");
                }
            }

            Assert.Empty(failures);

            // The same requests with links inside the tenant are accepted.
            foreach (var (path, body) in new[]
            {
                ("/api/contacts", Contact(alpha.Company.Id)),
                ("/api/deals", Deal(alpha.Stage.Id, alpha.AdminId, alpha.Company.Id, alpha.Contact.Id)),
                ("/api/tasks", Task(alpha.AdminId, alpha.Company.Id)),
                ("/api/activities", Activity(alpha.Company.Id))
            })
            {
                var response = await alice.PostAsJsonAsync(path, body);
                Assert.True(response.IsSuccessStatusCode, $"{path}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
            }
        }

        [Fact]
        public async Task Existing_Record_Cannot_Be_Relinked_To_Another_Tenant()
        {
            var alice = await App.WithTokenAsync("alpha", Alice);
            var deal = data.Alpha.Deal;

            var response = await alice.PutAsJsonAsync($"/api/deals/{deal.Id}", new { id = deal.Id, title = deal.Title, amount = 1, currency = "EUR", probability = 10, stageId = data.Beta.Stage.Id });

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            var stored = await App.WithDbAsync(db => db.Deals.IgnoreQueryFilters().AsNoTracking().SingleAsync(d => d.Id == deal.Id));
            Assert.Equal(data.Alpha.Stage.Id, stored.StageId);
        }

        [Fact]
        public async Task Read_Only_User_Cannot_Change_Tasks_Or_Activities()
        {
            var amy = await App.WithTokenAsync("alpha", Amy);
            var task = new TaskItem { Id = Guid.NewGuid(), TenantId = data.Alpha.Tenant.Id, Title = "Protected" };
            var activity = new Activity { Id = Guid.NewGuid(), TenantId = data.Alpha.Tenant.Id, Notes = "Protected" };
            await App.WithDbAsync(db =>
            {
                db.AddRange(task, activity);
                return db.SaveChangesAsync();
            });

            Assert.Equal(HttpStatusCode.Forbidden, (await amy.PutAsJsonAsync($"/api/tasks/{task.Id}", new { id = task.Id, title = "Changed", relatedTo = 0, priority = 0, status = 0 })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await amy.DeleteAsync($"/api/tasks/{task.Id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await amy.PutAsJsonAsync($"/api/activities/{activity.Id}", new { id = activity.Id, type = 0, relatedTo = 0, status = 0, notes = "Changed" })).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await amy.DeleteAsync($"/api/activities/{activity.Id}")).StatusCode);
        }

        // ---- Caches ----

        [Fact]
        public async Task Repeated_Url_Never_Serves_Another_Caller()
        {
            var url = $"/api/companies?search=&page=1&pageSize={Random.Shared.Next(20, 90)}";
            var alice = await App.WithTokenAsync("alpha", Alice);
            var bob = await App.WithTokenAsync("beta", Bob);

            Assert.Contains("Alpha Company", await alice.GetStringAsync(url));
            var repeated = await alice.GetAsync(url);
            var anonymous = await App.Anonymous("alpha").GetAsync(url);
            var foreignToken = await (await App.WithTokenAsync("alpha", Bob, issuedBy: "beta")).GetAsync(url);
            var otherTenant = await bob.GetStringAsync(url);

            Assert.False(repeated.Headers.Contains("Age"), "Protected responses must not be cached.");
            Assert.True(repeated.Headers.CacheControl?.NoStore);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            Assert.DoesNotContain("Alpha Company", await anonymous.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.Unauthorized, foreignToken.StatusCode);
            Assert.Contains("Beta Company", otherTenant);
            Assert.DoesNotContain("Alpha Company", otherTenant);
        }

        [Fact]
        public async Task Stage_Names_Are_Cached_Per_Tenant()
        {
            async Task<IDictionary<Guid, string>> StageNames(Tenant tenant)
            {
                await using var scope = App.Services.CreateAsyncScope();
                scope.ServiceProvider.GetRequiredService<ITenantContextAccessor>().Current = new TenantContext(tenant.Id, tenant.Slug, tenant.Name);
                return await scope.ServiceProvider.GetRequiredService<IPipelineService>().GetStageNameMapAsync();
            }

            var alpha = await StageNames(data.Alpha.Tenant);
            var beta = await StageNames(data.Beta.Tenant);

            Assert.Contains(data.Alpha.Stage.Id, alpha.Keys);
            Assert.Contains(data.Beta.Stage.Id, beta.Keys);
            Assert.DoesNotContain(data.Alpha.Stage.Id, beta.Keys);
        }

        // ---- Notifications ----

        [Fact]
        public async Task Hub_Rejects_Anonymous_And_Foreign_Connections()
        {
            var anonymous = await App.Anonymous("alpha").PostAsync("/hubs/notifications/negotiate?negotiateVersion=1", null);
            var foreign = await (await App.WithTokenAsync("beta", Alice, issuedBy: "alpha")).PostAsync("/hubs/notifications/negotiate?negotiateVersion=1", null);

            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, foreign.StatusCode);
        }

        [Fact]
        public async Task Reminders_Reach_Only_The_Owner_Or_The_Own_Tenant()
        {
            var marker = Guid.NewGuid().ToString("N")[..8];
            await App.WithDbAsync(db =>
            {
                db.Tasks.AddRange(
                    new TaskItem { Id = Guid.NewGuid(), TenantId = data.Alpha.Tenant.Id, Title = $"private-{marker}", DueAt = DateTime.UtcNow.AddMinutes(-5), OwnerId = data.Alpha.AdminId },
                    new TaskItem { Id = Guid.NewGuid(), TenantId = data.Alpha.Tenant.Id, Title = $"team-{marker}", DueAt = DateTime.UtcNow.AddMinutes(-5) },
                    new TaskItem { Id = Guid.NewGuid(), TenantId = data.Beta.Tenant.Id, Title = $"beta-{marker}", DueAt = DateTime.UtcNow.AddMinutes(-5) });
                return db.SaveChangesAsync();
            });
            await using var alice = await ConnectAsync("alpha", Alice);
            await using var amy = await ConnectAsync("alpha", Amy);
            await using var bob = await ConnectAsync("beta", Bob);

            await ActivatorUtilities.CreateInstance<RemindersSweepJob>(App.Services).Execute(null!);

            await alice.WaitForAsync($"team-{marker}");
            await amy.WaitForAsync($"team-{marker}");
            await bob.WaitForAsync($"beta-{marker}");
            await Task.Delay(500); // time for anything that must not arrive
            Assert.Equal([$"private-{marker}", $"team-{marker}"], alice.Titles(marker));
            Assert.Equal([$"team-{marker}"], amy.Titles(marker));
            Assert.Equal([$"beta-{marker}"], bob.Titles(marker));
        }

        private async Task<Listener> ConnectAsync(string tenant, string email)
        {
            var token = await App.GetTokenAsync(tenant, email);
            var connection = new HubConnectionBuilder()
                .WithUrl(new Uri(PostgresApp.Url(tenant), "/hubs/notifications"), o =>
                {
                    o.Transports = HttpTransportType.LongPolling;
                    o.HttpMessageHandlerFactory = _ => App.Server.CreateHandler();
                    o.AccessTokenProvider = () => Task.FromResult<string?>(token.AccessToken);
                })
                .Build();
            var listener = new Listener(connection);
            await connection.StartAsync();
            return listener;
        }

        private sealed class Listener : IAsyncDisposable
        {
            private readonly HubConnection _connection;
            private readonly ConcurrentQueue<string> _received = new();

            public Listener(HubConnection connection)
            {
                _connection = connection;
                connection.On<JsonElement>("notify", m => _received.Enqueue(m.GetProperty("body").GetString()!));
            }

            public string[] Titles(string marker)
                => _received.Where(b => b.Contains(marker)).Select(b => b.Split('\'')[1]).Order().ToArray();

            public async Task WaitForAsync(string title)
            {
                var deadline = DateTime.UtcNow.AddSeconds(15);
                while (!_received.Any(b => b.Contains(title)))
                {
                    Assert.True(DateTime.UtcNow < deadline, $"'{title}' was not received.");
                    await Task.Delay(50);
                }
            }

            public ValueTask DisposeAsync() => _connection.DisposeAsync();
        }

        // ---- Attachments ----

        [Fact]
        public async Task Attachment_Is_Only_Available_To_Its_Tenant()
        {
            var id = await App.WithDbAsync(async db =>
            {
                var storage = App.Services.GetRequiredService<IFileStorage>();
                var path = await storage.SaveAsync(new MemoryStream(Encoding.UTF8.GetBytes("alpha secret")), "a.txt", "text/plain", data.Alpha.Tenant.Id, "alpha", default);
                var attachment = new Attachment { Id = Guid.NewGuid(), TenantId = data.Alpha.Tenant.Id, FileName = "a.txt", ContentType = "text/plain", BlobRef = path, RelatedTo = RelatedToType.Company, RelatedId = data.Alpha.Company.Id };
                db.Add(attachment);
                await db.SaveChangesAsync();
                return attachment.Id;
            });
            var amy = await App.WithTokenAsync("alpha", Amy);
            var bob = await App.WithTokenAsync("beta", Bob);

            var own = await amy.GetAsync($"/attachments/{id}");
            Assert.Equal("alpha secret", await own.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.NotFound, (await bob.GetAsync($"/attachments/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Redirect, (await App.Anonymous("alpha").GetAsync($"/attachments/{id}")).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await (await App.WithTokenAsync("alpha", Bob, issuedBy: "beta")).GetAsync($"/attachments/{id}")).StatusCode);
            Assert.True(own.Headers.CacheControl?.NoStore);
        }

        [Fact]
        public async Task Attachment_Files_Are_Not_Served_As_Static_Files()
        {
            // The default storage location, which every other test overrides.
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), new() { ["Attachments:UploadsRootPath"] = null });
            var storage = app.Services.GetRequiredService<IFileStorage>();
            var path = await storage.SaveAsync(new MemoryStream(Encoding.UTF8.GetBytes("alpha secret")), "a.txt", "text/plain", Guid.NewGuid(), "alpha", default);
            try
            {
                var response = await app.Anonymous("alpha").GetAsync($"/uploads/{path.Replace('\\', '/')}");

                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
            finally
            {
                await storage.DeleteAsync(path, default);
            }
        }

        // ---- Refresh tokens ----

        [Fact]
        public async Task Refresh_Token_Can_Be_Used_Once_Under_Concurrency()
        {
            var token = await App.GetTokenAsync("alpha", Alice);
            var client = App.Anonymous("alpha");

            var responses = await Task.WhenAll(Enumerable.Range(0, 12).Select(_ => client.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(token.RefreshToken))));

            Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
            Assert.All(responses, r => Assert.True(r.StatusCode is HttpStatusCode.OK or HttpStatusCode.Unauthorized, r.StatusCode.ToString()));
        }

        [Fact]
        public async Task Refresh_Token_Presented_To_Another_Tenant_Changes_Nothing()
        {
            var alpha = App.Anonymous("alpha");
            var first = await App.GetTokenAsync("alpha", Alice);
            var second = (await (await alpha.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken))).Content.ReadFromJsonAsync<LoginResponse>())!;

            var foreign = await App.Anonymous("beta").PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(first.RefreshToken));
            var own = await alpha.PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(second.RefreshToken));

            Assert.Equal(HttpStatusCode.Unauthorized, foreign.StatusCode);
            Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        }
    }
}
