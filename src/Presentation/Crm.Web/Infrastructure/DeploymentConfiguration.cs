namespace Crm.Web.Infrastructure
{
    using System.Net;
    using System.Reflection;
    using System.Text;
    using Crm.Application.Common.Multitenancy;
    using Crm.Infrastructure.Files;
    using Crm.Infrastructure.Identity;
    using Microsoft.AspNetCore.HttpOverrides;
    using Npgsql;

    /// <summary>
    /// Refuses to start a deployed application on an unsafe configuration. It reports the names of the
    /// offending settings, never their values.
    /// </summary>
    public static class DeploymentConfiguration
    {
        public const string TestingEnvironment = "Testing";

        private const int MinJwtKeyBytes = 32;
        private const int MinAdminPasswordLength = 12;

        // Values that have been published in this repository, or that only mark a place to fill in.
        private static readonly string[] PlaceholderMarkers = ["CHANGE_ME", "CHANGEME", "dev-key", "yourdomain", "example.com"];

        private static readonly string[] CommonDatabasePasswords = ["postgres", "password", "admin", "crm"];

        public static bool IsDeployed(this IHostEnvironment env) => !env.IsDevelopment() && !env.IsEnvironment(TestingEnvironment);

        /// <summary>
        /// "Testing" relaxes HTTPS, uses an in-memory key ring and exposes a claims endpoint. It is meant for
        /// the in-process test host, whose entry assembly is the test runner, and never for the application itself.
        /// </summary>
        public static void EnsureTestingIsInProcess(IHostEnvironment env, Assembly? entryAssembly)
        {
            if (env.IsEnvironment(TestingEnvironment) && entryAssembly == typeof(DeploymentConfiguration).Assembly)
            {
                throw new InvalidOperationException("The Testing environment is only available to the automated test host.");
            }
        }

        public static void EnsureValid(IConfiguration configuration, IWebHostEnvironment env)
        {
            if (!env.IsDeployed())
            {
                return;
            }

            var errors = GetErrors(configuration, env.ContentRootPath, env.WebRootPath);
            if (errors.Count > 0)
            {
                throw new InvalidOperationException(
                    $"Refusing to start in '{env.EnvironmentName}' with an invalid configuration:{Environment.NewLine}- {string.Join($"{Environment.NewLine}- ", errors)}");
            }
        }

        public static IReadOnlyList<string> GetErrors(IConfiguration configuration, string contentRoot, string? webRoot)
        {
            var errors = new List<string>();

            CheckDatabase(configuration.GetConnectionString("DefaultConnection"), errors);

            var jwtKey = configuration["Jwt:Key"];
            if (IsMissingOrPlaceholder(jwtKey) || Encoding.UTF8.GetByteCount(jwtKey!) < MinJwtKeyBytes || jwtKey!.Distinct().Count() < 10)
            {
                errors.Add($"Jwt:Key must be a random secret of at least {MinJwtKeyBytes} bytes.");
            }

            foreach (var key in new[] { "Jwt:Issuer", "Jwt:Audience" })
            {
                if (IsMissingOrPlaceholder(configuration[key]))
                {
                    errors.Add($"{key} is required.");
                }
            }

            if (configuration.GetValue<int?>("Jwt:AccessTokenMinutes") is int minutes and (< 1 or > 1440))
            {
                errors.Add("Jwt:AccessTokenMinutes must be between 1 and 1440.");
            }

            if (configuration.GetValue<int?>("Session:RevalidationSeconds") is int seconds and (< 5 or > 300))
            {
                errors.Add("Session:RevalidationSeconds must be between 5 and 300.");
            }

            if (IsMissingOrPlaceholder(configuration["Tenancy:BaseDomain"]))
            {
                errors.Add("Tenancy:BaseDomain must be the real base domain of the tenant hosts.");
            }

            var hosts = (configuration["AllowedHosts"] ?? string.Empty).Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (hosts.Length == 0 || hosts.Any(h => h is "*" or "[::]" or "0.0.0.0"))
            {
                errors.Add("AllowedHosts must list the served host names, for example *.crm.example.org.");
            }

            var uploads = LocalFileStorage.ResolveRoot(configuration["Attachments:UploadsRootPath"], contentRoot);
            if (LocalFileStorage.IsInsideWebRoot(uploads, contentRoot, webRoot))
            {
                errors.Add("Attachments:UploadsRootPath must be outside wwwroot.");
            }

            var adminPassword = configuration["Seed:AdminPassword"];
            if (!string.IsNullOrEmpty(adminPassword)
                && (adminPassword == IdentitySeeder.PublishedAdminPassword || adminPassword.Length < MinAdminPasswordLength || IsMissingOrPlaceholder(adminPassword)))
            {
                errors.Add($"Seed:AdminPassword must be a private password of at least {MinAdminPasswordLength} characters.");
            }

            if (configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() is { } origins && origins.Any(o => o.Contains('*')))
            {
                errors.Add("Cors:AllowedOrigins must not contain wildcards.");
            }

            if (configuration.GetValue<bool>("Demo:Enabled")
                && string.Equals((configuration["Demo:TenantSlug"] ?? new DemoOptions().TenantSlug).Trim(), configuration["Tenancy:DefaultTenantSlug"]?.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("Demo:TenantSlug must differ from Tenancy:DefaultTenantSlug, the tenant of the administrator.");
            }

            CheckSandbox(configuration, errors);
            CheckReverseProxy(configuration, errors);
            return errors;
        }

        /// <summary>
        /// Trusts X-Forwarded-For and X-Forwarded-Proto only from the configured proxies (Caddy), one hop deep.
        /// X-Forwarded-Host is not read: Caddy passes the original Host, and the host selects the tenant.
        /// </summary>
        public static ForwardedHeadersOptions? CreateForwardedHeadersOptions(IConfiguration configuration)
        {
            var proxies = GetList(configuration, "ReverseProxy:KnownProxies");
            var networks = GetList(configuration, "ReverseProxy:KnownNetworks");
            if (proxies.Length == 0 && networks.Length == 0)
            {
                return null;
            }

            var options = new ForwardedHeadersOptions
            {
                ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
                ForwardLimit = 1
            };
            options.KnownProxies.Clear();
            options.KnownIPNetworks.Clear();
            foreach (var proxy in proxies)
            {
                options.KnownProxies.Add(IPAddress.Parse(proxy));
            }

            foreach (var network in networks)
            {
                options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
            }

            return options;
        }

        private static void CheckDatabase(string? connectionString, List<string> errors)
        {
            const string Name = "ConnectionStrings:DefaultConnection";
            if (IsMissingOrPlaceholder(connectionString))
            {
                errors.Add($"{Name} is required.");
                return;
            }

            try
            {
                var password = new NpgsqlConnectionStringBuilder(connectionString).Password;
                if (string.IsNullOrEmpty(password) || CommonDatabasePasswords.Contains(password, StringComparer.OrdinalIgnoreCase))
                {
                    errors.Add($"{Name} must use a private database password.");
                }
            }
            catch (ArgumentException)
            {
                errors.Add($"{Name} is not a valid PostgreSQL connection string.");
            }
        }

        private static void CheckSandbox(IConfiguration configuration, List<string> errors)
        {
            const string Section = $"{DemoOptions.Section}:{nameof(DemoOptions.Sandbox)}";
            var sandbox = new SandboxOptions();
            configuration.GetSection(Section).Bind(sandbox);
            if (!sandbox.Enabled)
            {
                return;
            }

            if (!configuration.GetValue<bool>("Demo:Enabled"))
            {
                errors.Add($"{Section}:Enabled needs Demo:Enabled. Never switch it on in an instance with real data.");
            }

            Range(nameof(sandbox.LifetimeMinutes), sandbox.LifetimeMinutes, 5, 240);
            Range(nameof(sandbox.MaxWorkspaces), sandbox.MaxWorkspaces, 1, 100);
            Range(nameof(sandbox.MaxWorkspacesPerAddress), sandbox.MaxWorkspacesPerAddress, 1, 100);
            Range(nameof(sandbox.MaxRecords), sandbox.MaxRecords, 150, 5000);
            Range(nameof(sandbox.MaxChanges), sandbox.MaxChanges, 10, 20_000);
            Range(nameof(sandbox.MaxTextLength), sandbox.MaxTextLength, 1000, 10_000);
            Range(nameof(sandbox.MaxFiles), sandbox.MaxFiles, 1, 100);
            Range(nameof(sandbox.MaxFileBytes), sandbox.MaxFileBytes, 1024, 10 * 1024 * 1024);
            Range(nameof(sandbox.MaxTotalFileBytes), sandbox.MaxTotalFileBytes, 1024, 100 * 1024 * 1024);

            void Range(string name, long value, long min, long max)
            {
                if (value < min || value > max)
                {
                    errors.Add($"{Section}:{name} must be between {min} and {max}.");
                }
            }
        }

        private static void CheckReverseProxy(IConfiguration configuration, List<string> errors)
        {
            // ASPNETCORE_FORWARDEDHEADERS_ENABLED makes the framework trust forwarded headers from anyone.
            if (configuration.GetValue<bool>("ForwardedHeaders_Enabled"))
            {
                errors.Add("ASPNETCORE_FORWARDEDHEADERS_ENABLED must not be set. Use ReverseProxy:KnownProxies or ReverseProxy:KnownNetworks.");
            }

            var proxies = GetList(configuration, "ReverseProxy:KnownProxies");
            var networks = GetList(configuration, "ReverseProxy:KnownNetworks");
            if (proxies.Any(p => !IPAddress.TryParse(p, out var ip) || ip.Equals(IPAddress.Any) || ip.Equals(IPAddress.IPv6Any)))
            {
                errors.Add("ReverseProxy:KnownProxies must contain IP addresses.");
            }

            if (networks.Any(n => !System.Net.IPNetwork.TryParse(n, out var network) || network.PrefixLength < 8))
            {
                errors.Add("ReverseProxy:KnownNetworks must contain specific networks in CIDR notation (prefix of 8 or longer).");
            }

            if (proxies.Length == 0 && networks.Length == 0 && !configuration.GetValue<bool>("ReverseProxy:DirectTls"))
            {
                errors.Add("ReverseProxy:KnownProxies or ReverseProxy:KnownNetworks is required, or ReverseProxy:DirectTls=true when Kestrel terminates TLS itself.");
            }
        }

        private static string[] GetList(IConfiguration configuration, string key)
            => (configuration.GetSection(key).Get<string[]>() ?? (configuration[key] ?? string.Empty).Split([',', ';']))
                .Select(v => v.Trim())
                .Where(v => v.Length > 0)
                .ToArray();

        private static bool IsMissingOrPlaceholder(string? value)
            => string.IsNullOrWhiteSpace(value) || PlaceholderMarkers.Any(m => value.Contains(m, StringComparison.OrdinalIgnoreCase));
    }
}
