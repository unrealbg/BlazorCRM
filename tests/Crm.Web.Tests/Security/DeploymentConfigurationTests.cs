namespace Crm.Web.Tests.Security
{
    using Crm.Web.Infrastructure;
    using Microsoft.Extensions.Configuration;
    using Microsoft.Extensions.FileProviders;
    using Microsoft.Extensions.Hosting;

    public class DeploymentConfigurationTests
    {
        private static readonly string ContentRoot = Path.Combine(Path.GetTempPath(), "blazorcrm-config");

        private static Dictionary<string, string?> Valid() => new()
        {
            ["ConnectionStrings:DefaultConnection"] = "Host=db;Database=crm;Username=crm_app;Password=9f4c1f0e7a",
            ["Jwt:Key"] = "q8Zr1mXc5vT0nYb7Lk3Wd9Hs2Pf6Jg4AeRuVi+Mo/=",
            ["Jwt:Issuer"] = "BlazorCrm",
            ["Jwt:Audience"] = "BlazorCrmClients",
            ["Tenancy:BaseDomain"] = "crm.demo.test",
            ["AllowedHosts"] = "*.crm.demo.test",
            ["ReverseProxy:KnownNetworks"] = "172.28.0.0/16"
        };

        private static IReadOnlyList<string> Errors(params (string Key, string? Value)[] changes)
        {
            var settings = Valid();
            foreach (var (key, value) in changes)
            {
                settings[key] = value;
            }

            return DeploymentConfiguration.GetErrors(new ConfigurationBuilder().AddInMemoryCollection(settings).Build(), ContentRoot, null);
        }

        [Fact]
        public void Complete_Configuration_Is_Accepted()
        {
            Assert.Empty(Errors());
            Assert.Empty(Errors(("ReverseProxy:KnownNetworks", null), ("ReverseProxy:DirectTls", "true")));
        }

        [Theory]
        [InlineData("ConnectionStrings:DefaultConnection", null)]
        [InlineData("ConnectionStrings:DefaultConnection", "Host=db;Database=crm;Username=postgres;Password=postgres")]
        [InlineData("ConnectionStrings:DefaultConnection", "Host=db;Database=crm;Username=postgres")]
        [InlineData("ConnectionStrings:DefaultConnection", "not a connection string")]
        [InlineData("Jwt:Key", "")]
        [InlineData("Jwt:Key", "short")]
        [InlineData("Jwt:Key", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
        [InlineData("Jwt:Issuer", null)]
        [InlineData("Jwt:Audience", " ")]
        [InlineData("Jwt:AccessTokenMinutes", "100000")]
        [InlineData("Session:RevalidationSeconds", "0")]
        [InlineData("Session:RevalidationSeconds", "3600")]
        [InlineData("Tenancy:BaseDomain", "crm.yourdomain.com")]
        [InlineData("AllowedHosts", "crm.demo.test;*")]
        [InlineData("Attachments:UploadsRootPath", "wwwroot/uploads")]
        [InlineData("Seed:AdminPassword", "Short1!")]
        [InlineData("Cors:AllowedOrigins:0", "*")]
        [InlineData("ReverseProxy:KnownNetworks", "0.0.0.0/0")]
        [InlineData("ReverseProxy:KnownNetworks", "::/0")]
        [InlineData("ReverseProxy:KnownNetworks", "garbage")]
        [InlineData("ReverseProxy:KnownProxies:0", "0.0.0.0")]
        [InlineData("ForwardedHeaders_Enabled", "true")]
        public void Unsafe_Value_Is_Reported_By_Name_Only(string key, string? value)
        {
            var error = Assert.Single(Errors((key, value)));

            Assert.Contains(key.Split(":0")[0], error, StringComparison.OrdinalIgnoreCase);
            if (value is { Length: > 5 } and not "wwwroot/uploads")
            {
                Assert.DoesNotContain(value, error);
            }
        }

        [Theory]
        [InlineData("Enabled", "true", "false", "needs Demo:Enabled")]
        [InlineData("LifetimeMinutes", "0", "true", "between 5 and 240")]
        [InlineData("LifetimeMinutes", "100000", "true", "between 5 and 240")]
        [InlineData("MaxWorkspaces", "1000000", "true", "between 1 and 100")]
        [InlineData("MaxWorkspacesPerAddress", "0", "true", "between 1 and 100")]
        [InlineData("MaxRecords", "100", "true", "between 150 and 5000")]
        [InlineData("MaxChanges", "-1", "true", "between 10 and 20000")]
        [InlineData("MaxTextLength", "10", "true", "between 1000 and 10000")]
        [InlineData("MaxFiles", "5000", "true", "between 1 and 100")]
        [InlineData("MaxFileBytes", "0", "true", "between 1024 and")]
        [InlineData("MaxTotalFileBytes", "0", "true", "between 1024 and")]
        public void Demo_Workspaces_Need_The_Demo_And_Sensible_Limits(string name, string value, string demo, string expected)
        {
            var error = Assert.Single(Errors(("Demo:Enabled", demo), ("Demo:Sandbox:Enabled", "true"), ($"Demo:Sandbox:{name}", value)));

            Assert.StartsWith($"Demo:Sandbox:{name} ", error, StringComparison.Ordinal);
            Assert.Contains(expected, error, StringComparison.Ordinal);
            Assert.Empty(Errors(("Demo:Enabled", "true"), ("Demo:Sandbox:Enabled", "true")));
        }

        [Theory]
        [InlineData(null, 30)]
        [InlineData("5", 5)]
        [InlineData("0", 5)] // an open page would otherwise check without a pause
        public void Open_Pages_Are_Checked_Again_After(string? configured, int seconds)
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection([new("Session:RevalidationSeconds", configured)]).Build();

            Assert.Equal(TimeSpan.FromSeconds(seconds), Crm.Infrastructure.Identity.UserSessionService.GetRevalidationInterval(configuration));
        }

        [Fact]
        public void Testing_Environment_Is_Refused_For_The_Published_Application()
        {
            var testing = new Env("Testing");

            Assert.Throws<InvalidOperationException>(() => DeploymentConfiguration.EnsureTestingIsInProcess(testing, typeof(Program).Assembly));
            DeploymentConfiguration.EnsureTestingIsInProcess(testing, typeof(DeploymentConfigurationTests).Assembly);
            DeploymentConfiguration.EnsureTestingIsInProcess(new Env("Production"), typeof(Program).Assembly);
        }

        private sealed class Env(string name) : IHostEnvironment
        {
            public string EnvironmentName { get; set; } = name;
            public string ApplicationName { get; set; } = "Crm.Web";
            public string ContentRootPath { get; set; } = ContentRoot;
            public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
        }
    }
}
