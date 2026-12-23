namespace Crm.Web.Tests.Postgres
{
    using System.Net;
    using System.Net.Http.Headers;
    using System.Net.Http.Json;
    using System.Security.Claims;
    using System.Security.Cryptography;
    using System.Text.RegularExpressions;
    using Crm.Contracts.Auth;
    using Crm.Domain.Entities;
    using Crm.Infrastructure.Persistence;
    using Microsoft.AspNetCore.Hosting;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.AspNetCore.Mvc.Testing;
    using Microsoft.AspNetCore.TestHost;
    using Microsoft.Extensions.DependencyInjection;
    using Npgsql;
    using Testcontainers.PostgreSql;

    [CollectionDefinition(Name)]
    public sealed class PostgresCollection : ICollectionFixture<TwoTenants>
    {
        public const string Name = "PostgreSQL";
    }

    /// <summary>One disposable PostgreSQL server for the test run. Needs Docker, and fails without it.</summary>
    public sealed class PostgresServer : IAsyncLifetime
    {
        private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:17-alpine")
            .WithPassword(Guid.NewGuid().ToString("N"))
            .Build();

        /// <summary>Creates an empty database and returns its connection string.</summary>
        public async Task<string> NewDatabaseAsync()
        {
            var connection = new NpgsqlConnectionStringBuilder(_container.GetConnectionString());
            var name = $"crm_{Guid.NewGuid():N}";
            await using var source = NpgsqlDataSource.Create(connection);
            await using var command = source.CreateCommand($"CREATE DATABASE {name}");
            await command.ExecuteNonQueryAsync();
            connection.Database = name;
            return connection.ConnectionString;
        }

        public Task InitializeAsync() => _container.StartAsync();

        public Task DisposeAsync() => _container.DisposeAsync().AsTask();
    }

    /// <summary>The application in its deployed ("Production") configuration, with the real migrations.</summary>
    public sealed class PostgresApp : WebApplicationFactory<Program>
    {
        public const string BaseDomain = "crm.test";
        public const string DemoSlug = "showcase";
        public const string AdminPassword = "Synthetic-Admin-1!";

        private readonly Dictionary<string, string?> _settings;

        public PostgresApp(string connectionString, Dictionary<string, string?>? overrides = null)
        {
            _settings = new Dictionary<string, string?>
            {
                ["ConnectionStrings:DefaultConnection"] = connectionString,
                ["Database:AutoMigrate"] = "true",
                ["AllowedHosts"] = $"*.{BaseDomain}",
                ["Tenancy:BaseDomain"] = BaseDomain,
                ["Tenancy:DefaultTenantSlug"] = "alpha",
                ["Tenancy:DefaultTenantName"] = "Alpha",
                ["Jwt:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48)),
                ["Seed:AdminEmail"] = "alice@alpha.test",
                ["Seed:AdminPassword"] = AdminPassword,
                ["Attachments:UploadsRootPath"] = Path.Combine(Path.GetTempPath(), "blazorcrm-tests", Guid.NewGuid().ToString("N")),
                ["ReverseProxy:KnownProxies:0"] = "10.0.0.2",
                ["RateLimiting:AuthPermitLimit"] = "10000",
                ["RateLimiting:ApiPermitLimit"] = "10000",
                ["RateLimiting:DemoPermitLimit"] = "10000"
            };

            foreach (var (key, value) in overrides ?? [])
            {
                _settings[key] = value;
            }
        }

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Production");
            foreach (var (key, value) in _settings.Where(s => s.Value is not null))
            {
                builder.UseSetting(key, value);
            }
        }

        /// <summary>The server accepts 100 connections, and a stopped application would keep its idle ones for minutes.</summary>
        public override async ValueTask DisposeAsync()
        {
            await base.DisposeAsync();
            await using var connection = new NpgsqlConnection(_settings["ConnectionStrings:DefaultConnection"]);
            NpgsqlConnection.ClearPool(connection);
        }

        public static Uri Url(string tenant) => new($"https://{tenant}.{BaseDomain}");

        public HttpClient Anonymous(string tenant)
            => CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = true, BaseAddress = Url(tenant) });

        public async Task<LoginResponse> GetTokenAsync(string tenant, string email, string password = AdminPassword)
        {
            var response = await Anonymous(tenant).PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return (await response.Content.ReadFromJsonAsync<LoginResponse>())!;
        }

        /// <summary>A client with a token issued by <paramref name="issuedBy"/> that calls <paramref name="tenant"/>.</summary>
        public async Task<HttpClient> WithTokenAsync(string tenant, string email, string? issuedBy = null)
        {
            var client = Anonymous(tenant);
            var token = await GetTokenAsync(issuedBy ?? tenant, email);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            return client;
        }

        /// <summary>Signs in through the login form and returns the client and its raw session cookies.</summary>
        public Task<(HttpClient Client, HttpResponseMessage Response, string Cookies)> SignInAsync(string tenant, string email)
            => EnterAsync(Anonymous(tenant), "/login", "/auth/login", new() { ["Email"] = email, ["Password"] = AdminPassword });

        /// <summary>Enters the public demo with the button of its landing page.</summary>
        public Task<(HttpClient Client, HttpResponseMessage Response, string Cookies)> TryDemoAsync()
            => EnterAsync(Anonymous(DemoSlug), "/welcome", "/auth/demo", []);

        /// <summary>Starts a temporary workspace with the button of the landing page.</summary>
        public Task<(HttpClient Client, HttpResponseMessage Response, string Cookies)> TrySandboxAsync()
            => EnterAsync(Anonymous(DemoSlug), "/welcome", "/auth/sandbox", []);

        private static async Task<(HttpClient Client, HttpResponseMessage Response, string Cookies)> EnterAsync(HttpClient client, string page, string action, Dictionary<string, string> form)
        {
            var html = await client.GetStringAsync(page);
            form["__RequestVerificationToken"] = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            var response = await client.PostAsync(action, new FormUrlEncodedContent(form));
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            Assert.Equal("/", response.Headers.Location?.OriginalString);
            return (client, response, string.Join("; ", response.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0])));
        }

        /// <summary>Signs out through the form, as the browser that owns <paramref name="client"/>.</summary>
        public static async Task SignOutAsync(HttpClient client, string landsOn = "/login")
        {
            var html = await client.GetStringAsync("/logout");
            var antiforgery = Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;
            var response = await client.PostAsync("/auth/logout", new FormUrlEncodedContent(new Dictionary<string, string> { ["__RequestVerificationToken"] = antiforgery }));
            Assert.Equal(landsOn, response.Headers.Location?.OriginalString);
        }

        /// <summary>Sends a request with exactly these cookies, like another tab or a copy of the cookie.</summary>
        public async Task<HttpResponseMessage> GetWithCookiesAsync(string tenant, string path, string cookies)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, new Uri(Url(tenant), path));
            request.Headers.Add("Cookie", cookies);
            return await Server.CreateClient().SendAsync(request);
        }

        public async Task WithUsersAsync(string email, Func<UserManager<IdentityUser>, IdentityUser, Task> action)
        {
            await using var scope = Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            await action(users, (await users.FindByEmailAsync(email))!);
        }

        /// <summary>The system's view of the database, for test data and assertions.</summary>
        public async Task<T> WithDbAsync<T>(Func<CrmDbContext, Task<T>> action)
        {
            await using var scope = Services.CreateAsyncScope();
            await using var db = scope.ServiceProvider.SystemDb();
            return await action(db);
        }

        /// <summary>Sends a request as if it came from the given network address.</summary>
        public async Task<HttpResponseMessage> SendFromAsync(string remoteIp, string url, object? json = null, params (string Name, string Value)[] headers)
        {
            using var client = new HttpClient(Server.CreateHandler(ctx => ctx.Connection.RemoteIpAddress = IPAddress.Parse(remoteIp)));
            var request = new HttpRequestMessage(json is null ? HttpMethod.Get : HttpMethod.Post, url)
            {
                Content = json is null ? null : JsonContent.Create(json)
            };
            foreach (var (name, value) in headers)
            {
                request.Headers.Add(name, value);
            }

            return await client.SendAsync(request);
        }

        public async Task AddUserAsync(string email, string role, params Tenant[] memberships)
        {
            await using var scope = Services.CreateAsyncScope();
            var users = scope.ServiceProvider.GetRequiredService<UserManager<IdentityUser>>();
            var user = new IdentityUser { UserName = email, Email = email, EmailConfirmed = true };
            Assert.True((await users.CreateAsync(user, AdminPassword)).Succeeded);
            Assert.True((await users.AddToRoleAsync(user, role)).Succeeded);
            foreach (var tenant in memberships)
            {
                await users.AddClaimAsync(user, new Claim("tenant", tenant.Id.ToString()));
                await users.AddClaimAsync(user, new Claim("tenant_slug", tenant.Slug));
            }
        }
    }
}
