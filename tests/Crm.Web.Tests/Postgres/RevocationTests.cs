namespace Crm.Web.Tests.Postgres
{
    using System.Diagnostics;
    using System.Net;
    using System.Net.Http.Headers;
    using System.Net.Http.Json;
    using System.Security.Claims;
    using Crm.Application.Services;
    using Crm.Contracts.Auth;
    using Microsoft.AspNetCore.Identity;
    using Microsoft.EntityFrameworkCore;
    using Microsoft.Extensions.DependencyInjection;
    using static TwoTenants;

    /// <summary>
    /// What stops working, and when, after a sign-out or a change to the user. Another device stays signed in
    /// unless the change concerns the user as a whole.
    /// </summary>
    [Collection(PostgresCollection.Name)]
    public class RevocationTests(TwoTenants data)
    {
        private const string Companies = "/api/companies?page=1&pageSize=20";

        private PostgresApp App => data.App;

        [Fact]
        public async Task Web_Sign_Out_Ends_The_Session_In_Every_Tab_But_Not_On_Another_Device()
        {
            var email = await NewUserAsync();
            var (browser, _, cookies) = await App.SignInAsync("alpha", email);
            var (otherDevice, _, _) = await App.SignInAsync("alpha", email);
            var api = await App.GetTokenAsync("alpha", email);
            Assert.Equal(HttpStatusCode.OK, (await App.GetWithCookiesAsync("alpha", "/companies", cookies)).StatusCode);

            await PostgresApp.SignOutAsync(browser);

            Assert.Equal(HttpStatusCode.Redirect, (await App.GetWithCookiesAsync("alpha", "/companies", cookies)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await App.GetWithCookiesAsync("alpha", Companies, cookies)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await otherDevice.GetAsync("/companies")).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(api)).StatusCode);
            Assert.NotNull(await RefreshAsync(api));
        }

        [Fact]
        public async Task Signing_In_Again_Ends_The_Session_That_The_New_Cookie_Replaces()
        {
            var email = await NewUserAsync();
            var (browser, _, cookies) = await App.SignInAsync("alpha", email);
            var html = await browser.GetStringAsync("/login");
            var antiforgery = System.Text.RegularExpressions.Regex.Match(html, "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"").Groups[1].Value;

            var login = await browser.PostAsync("/auth/login", new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["__RequestVerificationToken"] = antiforgery,
                ["Email"] = email,
                ["Password"] = PostgresApp.AdminPassword
            }));

            Assert.Equal("/", login.Headers.Location?.OriginalString);
            Assert.Equal(HttpStatusCode.OK, (await browser.GetAsync("/companies")).StatusCode);
            Assert.Equal(HttpStatusCode.Redirect, (await App.GetWithCookiesAsync("alpha", "/companies", cookies)).StatusCode);
        }

        [Fact]
        public async Task Api_Sign_Out_Ends_The_Access_And_Refresh_Token_But_Not_Another_Device()
        {
            var email = await NewUserAsync();
            var token = await App.GetTokenAsync("alpha", email);
            var otherDevice = await App.GetTokenAsync("alpha", email);
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(token)).StatusCode);

            var logout = await Client(token).PostAsJsonAsync("/api/auth/logout", new LogoutRequest(null));

            Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(token)).StatusCode);
            Assert.Null(await RefreshAsync(token));
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(otherDevice)).StatusCode);
            Assert.NotNull(await RefreshAsync(otherDevice));
        }

        [Fact]
        public async Task Replayed_Refresh_Token_Ends_Its_Session_But_Not_Another_Device()
        {
            var email = await NewUserAsync();
            var first = await App.GetTokenAsync("alpha", email);
            var otherDevice = await App.GetTokenAsync("alpha", email);
            var second = (await RefreshAsync(first))!;
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(second)).StatusCode);

            Assert.Null(await RefreshAsync(first));

            Assert.Null(await RefreshAsync(second));
            Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(first)).StatusCode);
            Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(second)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(otherDevice)).StatusCode);
            Assert.NotNull(await RefreshAsync(otherDevice));
        }

        [Theory]
        [InlineData("membership")]
        [InlineData("password")]
        [InlineData("lockout")]
        [InlineData("account")]
        public async Task Issued_Credentials_Stop_Working_With_The_Next_Request(string change)
        {
            var email = await NewUserAsync();
            var (_, _, cookies) = await App.SignInAsync("alpha", email);
            var token = await App.GetTokenAsync("alpha", email);

            // Warm every cache that could answer instead of the check.
            string[] urls = [Companies, "/api/companies/industries", "/api/search?q=alpha"];
            foreach (var url in urls.Concat(urls))
            {
                Assert.Equal(HttpStatusCode.OK, (await GetAsync(token, url)).StatusCode);
                Assert.Equal(HttpStatusCode.OK, (await App.GetWithCookiesAsync("alpha", url, cookies)).StatusCode);
            }

            await App.WithUsersAsync(email, async (users, user) => Assert.True((change switch
            {
                "membership" => await users.RemoveClaimAsync(user, new Claim("tenant", data.Alpha.Tenant.Id.ToString())),
                "password" => await users.ChangePasswordAsync(user, PostgresApp.AdminPassword, "Another-Synthetic-1!"),
                "lockout" => await users.SetLockoutEndDateAsync(user, DateTimeOffset.UtcNow.AddHours(1)),
                _ => await users.DeleteAsync(user)
            }).Succeeded));

            foreach (var url in urls)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(token, url)).StatusCode);
                Assert.Equal(HttpStatusCode.Unauthorized, (await App.GetWithCookiesAsync("alpha", url, cookies)).StatusCode);
            }

            Assert.Null(await RefreshAsync(token));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task Membership_That_Is_Granted_Again_Does_Not_Revive_Old_Sign_Ins(bool usedWhileRemoved)
        {
            var email = await NewUserAsync();
            var (_, _, cookies) = await App.SignInAsync("alpha", email);
            var token = await App.GetTokenAsync("alpha", email);
            await using var circuit = await TestCircuit.OpenAsync(App, "alpha", email);
            var membership = new Claim("tenant", data.Alpha.Tenant.Id.ToString());

            await App.WithUsersAsync(email, async (users, user) => Assert.True((await users.RemoveClaimAsync(user, membership)).Succeeded));
            if (usedWhileRemoved)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(token)).StatusCode);
            }

            await App.WithUsersAsync(email, async (users, user) => Assert.True((await users.AddClaimAsync(user, membership)).Succeeded));

            Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(token)).StatusCode);
            Assert.Null(await RefreshAsync(token));
            Assert.Equal(HttpStatusCode.Unauthorized, (await App.GetWithCookiesAsync("alpha", Companies, cookies)).StatusCode);
            await Assert.ThrowsAsync<Crm.Application.Common.Behaviors.PermissionDeniedException>(() => circuit.Services.GetRequiredService<ICompanyService>().UpsertAsync(new() { Name = "Revived" }));
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(await App.GetTokenAsync("alpha", email))).StatusCode); // a new sign-in works
        }

        [Fact]
        public async Task Membership_Cannot_Be_Rewritten_To_Another_Tenant_And_Back()
        {
            var email = await NewUserAsync();

            await App.WithUsersAsync(email, async (users, user) => await Assert.ThrowsAsync<InvalidOperationException>(()
                => users.ReplaceClaimAsync(user, new Claim("tenant", data.Alpha.Tenant.Id.ToString()), new Claim("tenant", data.Beta.Tenant.Id.ToString()))));

            Assert.Equal(HttpStatusCode.OK, (await GetAsync(await App.GetTokenAsync("alpha", email))).StatusCode);
        }

        [Fact]
        public async Task Failed_Passwords_Lock_New_Sign_Ins_But_Not_The_Open_Session()
        {
            var email = await NewUserAsync();
            var token = await App.GetTokenAsync("alpha", email);
            Task<HttpResponseMessage> SignIn(string password) => App.Anonymous("alpha").PostAsJsonAsync("/api/auth/login", new LoginRequest(email, password));
            for (var i = 0; i < 5; i++)
            {
                Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn("wrong")).StatusCode);
            }

            Assert.Equal(HttpStatusCode.Unauthorized, (await SignIn(PostgresApp.AdminPassword)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(token)).StatusCode);
        }

        [Fact]
        public async Task Role_Change_Applies_To_Warmed_Caches_And_Issued_Credentials()
        {
            var email = await NewUserAsync();
            var token = await App.GetTokenAsync("alpha", email);
            var name = $"Warm {Guid.NewGuid():N}";
            var url = $"/api/companies?search={Uri.EscapeDataString(name)}&page=1&pageSize=20";
            Assert.DoesNotContain(name, await (await GetAsync(token, url)).Content.ReadAsStringAsync());

            Assert.Equal(HttpStatusCode.OK, (await Client(token).PostAsJsonAsync("/api/companies", new { name })).StatusCode);
            var warmed = await GetAsync(token, url);
            await App.WithUsersAsync(email, async (users, user) =>
            {
                Assert.True((await users.RemoveFromRoleAsync(user, "Admin")).Succeeded);
                Assert.True((await users.AddToRoleAsync(user, "User")).Succeeded);
            });

            Assert.False(warmed.Headers.Contains("Age"), "The response came from a cache.");
            Assert.Contains(name, await warmed.Content.ReadAsStringAsync());
            Assert.Equal(HttpStatusCode.OK, (await GetAsync(token, url)).StatusCode); // a User may still read
            Assert.Equal(HttpStatusCode.Forbidden, (await Client(token).PostAsJsonAsync("/api/companies", new { name = "Denied" })).StatusCode);
            var refreshed = (await RefreshAsync(token))!;
            Assert.Equal(HttpStatusCode.Forbidden, (await Client(refreshed).PostAsJsonAsync("/api/companies", new { name = "Denied" })).StatusCode);
        }

        [Theory]
        [InlineData("role")]
        [InlineData("membership")]
        [InlineData("sign-out")]
        public async Task Open_Circuit_Stops_Reading_Within_The_Revalidation_Interval(string change)
        {
            const int seconds = 5;
            await using var app = new PostgresApp(await data.Server.NewDatabaseAsync(), new() { ["Session:RevalidationSeconds"] = $"{seconds}" });
            var tenant = await app.WithDbAsync(db => db.Tenants.SingleAsync());
            await app.AddUserAsync("eve@alpha.test", "Admin", tenant);
            await app.AddUserAsync("dan@alpha.test", "Admin", tenant);
            await using var circuit = await TestCircuit.OpenAsync(app, "alpha", "eve@alpha.test");
            await using var unaffected = await TestCircuit.OpenAsync(app, "alpha", "dan@alpha.test");
            var ended = new TaskCompletionSource();
            circuit.Authentication.AuthenticationStateChanged += async state =>
            {
                if ((await state).User.Identity?.IsAuthenticated != true)
                {
                    ended.TrySetResult();
                }
            };

            if (change == "sign-out")
            {
                await PostgresApp.SignOutAsync(circuit.Client);
            }
            else
            {
                await app.WithUsersAsync("eve@alpha.test", async (users, user) => Assert.True((change == "role"
                    ? await users.RemoveFromRoleAsync(user, "Admin")
                    : await users.RemoveClaimAsync(user, new Claim("tenant", tenant.Id.ToString()))).Succeeded));
            }

            var elapsed = Stopwatch.StartNew();
            await ended.Task.WaitAsync(TimeSpan.FromSeconds(seconds + 3)); // the check itself needs a moment
            Assert.InRange(elapsed.Elapsed.TotalSeconds, 0, seconds + 3);
            await Task.Delay(TimeSpan.FromSeconds(1));

            Assert.Null(Crm.Application.Common.Multitenancy.TenantClaims.GetActiveTenantId((await circuit.Authentication.GetAuthenticationStateAsync()).User));
            Assert.True((await unaffected.Authentication.GetAuthenticationStateAsync()).User.Identity!.IsAuthenticated);
        }

        private async Task<string> NewUserAsync()
        {
            var email = $"eve-{Guid.NewGuid():N}@alpha.test";
            await App.AddUserAsync(email, "Admin", data.Alpha.Tenant);
            return email;
        }

        private HttpClient Client(LoginResponse token)
        {
            var client = App.Anonymous("alpha");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
            return client;
        }

        private Task<HttpResponseMessage> GetAsync(LoginResponse token, string url = Companies) => Client(token).GetAsync(url);

        private async Task<LoginResponse?> RefreshAsync(LoginResponse token)
        {
            var response = await App.Anonymous("alpha").PostAsJsonAsync("/api/auth/refresh", new RefreshRequest(token.RefreshToken));
            return response.IsSuccessStatusCode ? await response.Content.ReadFromJsonAsync<LoginResponse>() : null;
        }
    }
}
