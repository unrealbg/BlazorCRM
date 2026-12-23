using Crm.Web.Components;
using Crm.Application.Services;
using Crm.Infrastructure.Services;
using Crm.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Crm.Infrastructure.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;
using Crm.Infrastructure.Sandbox;
using Crm.Infrastructure.Seeding;
using Crm.Application;
using Crm.Application.Common.Behaviors;
using Crm.Application.Common.Multitenancy;
using Crm.Infrastructure.Multitenancy;
using Crm.Application.Security;
using Serilog;
using Quartz;
using Crm.Infrastructure.Jobs;
using Crm.Application.Files;
using Crm.Infrastructure.Files;
using Crm.Application.Common.Abstractions;
using Crm.Application.Notifications;
using Crm.Infrastructure.Notifications;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authentication;
using Microsoft.IdentityModel.Tokens;
using System.Globalization;
using System.Text;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using Crm.Infrastructure.Security;
using Crm.Contracts.Auth;
using Crm.Contracts.Paging;
using Crm.Contracts.Search;
using MediatR;
using Crm.Application.Companies;
using Crm.Application.Contacts;
using Crm.Application.Dashboard;
using Crm.Application.Deals;
using Crm.Application.Activities;
using Crm.Application.Tasks;
using Asp.Versioning;

using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.DataProtection;

using OpenTelemetry.Trace;
using OpenTelemetry.Metrics;
using Crm.Web.Infrastructure;

using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;
using Crm.Domain.Entities;

// The interface is in English: amounts and dates must not depend on the language of the server.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.DefaultThreadCurrentUICulture = CultureInfo.GetCultureInfo("en-US");

var builder = WebApplication.CreateBuilder(args);

DeploymentConfiguration.EnsureTestingIsInProcess(builder.Environment, System.Reflection.Assembly.GetEntryAssembly());
DeploymentConfiguration.EnsureValid(builder.Configuration, builder.Environment);

var isDeployed = builder.Environment.IsDeployed();
if (builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(builder.Configuration["Jwt:Key"]))
{
    // Nothing to configure and nothing to publish: tokens just stop working after a restart.
    builder.Configuration["Jwt:Key"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(48));
}

// Serilog
builder.Host.UseSerilog((ctx, lc) =>
{
    lc.ReadFrom.Configuration(ctx.Configuration);
});

// Add services to the container.
builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents();

// Antiforgery (used by HTML form endpoints)
builder.Services.AddAntiforgery(o => ConfigureCookie(o.Cookie, "Antiforgery"));

// ProblemDetails for consistent API errors
builder.Services.AddProblemDetails();

// API Versioning
builder.Services.AddApiVersioning(o =>
{
    o.DefaultApiVersion = new ApiVersion(1, 0);
    o.AssumeDefaultVersionWhenUnspecified = true;
    o.ReportApiVersions = true;
});

// Provide AuthenticationState for AuthorizeView/AuthorizeRouteView
builder.Services.AddCascadingAuthenticationState();

// Application layer
// Behaviors run in registration order: check permissions before validating the request.
builder.Services.AddScoped(typeof(IPipelineBehavior<,>), typeof(PermissionBehavior<,>));
builder.Services.AddApplication();
builder.Services.AddScoped<IPermissionEvaluator, PermissionEvaluator>();
builder.Services.AddScoped<IMutationAuthorizer, MutationAuthorizer>();

// Tenant provider
builder.Services.AddHttpContextAccessor();
builder.Services.Configure<TenantOptions>(builder.Configuration.GetSection("Tenancy"));
builder.Services.Configure<DemoOptions>(builder.Configuration.GetSection(DemoOptions.Section));
builder.Services.Configure<AttachmentStorageOptions>(builder.Configuration.GetSection("Attachments"));
builder.Services.AddScoped<ITenantResolver, SubdomainTenantResolver>();
builder.Services.AddScoped<ITenantContextAccessor, TenantContextAccessor>();
builder.Services.AddScoped<ITenantProvider, ScopedTenantProvider>();
builder.Services.AddScoped<IDbContextFactory<CrmDbContext>, TenantDbContextFactory>();
builder.Services.AddScoped<ITenantUserDirectory, TenantUserDirectory>();
builder.Services.AddScoped<CurrentPrincipal>();
builder.Services.AddScoped<ICurrentPrincipal>(sp => sp.GetRequiredService<CurrentPrincipal>());
builder.Services.AddScoped<CircuitHandler, TenantCircuitHandler>();
builder.Services.AddScoped<UserSessionService>();
builder.Services.AddScoped<AuthenticationStateProvider, RevalidatingSessionStateProvider>();
builder.Services.AddScoped<IUserTenantMembership, IdentityUserTenantMembership>();
builder.Services.AddScoped<ICurrentUser, CurrentUser>();

// Files
builder.Services.AddSingleton<IFileStorage, LocalFileStorage>();
builder.Services.AddScoped<IAttachmentService, EfAttachmentService>();

// Temporary workspaces of the public demo
builder.Services.AddScoped<SandboxWorkspaceService>();

// Caching
builder.Services.AddMemoryCache();

// EF Core + Identity
var configuredConnStr = builder.Configuration.GetConnectionString("DefaultConnection");
if (string.IsNullOrWhiteSpace(configuredConnStr) && !builder.Environment.IsEnvironment(DeploymentConfiguration.TestingEnvironment))
{
    throw new InvalidOperationException(
        "Connection string 'DefaultConnection' is not configured. For local development run: dotnet user-secrets set \"ConnectionStrings:DefaultConnection\" \"...\"");
}

if (builder.Environment.IsDevelopment())
{
    var bootstrapLogger = LoggerFactory.Create(lb => lb.AddConsole()).CreateLogger("DbBootstrap");
    await EnsurePostgresDatabaseExistsAsync(configuredConnStr!, bootstrapLogger);
}

if (builder.Environment.IsEnvironment("Testing"))
{
    builder.Services.AddDataProtection();
}
else
{
    builder.Services.AddDbContext<CrmDbContext>(options => options.UseNpgsql(configuredConnStr));
    builder.Services.AddDataProtection().PersistKeysToDbContext<CrmDbContext>();

    // Ensure Quartz schema BEFORE scheduler starts
    await EnsureQuartzSchemaAsync(configuredConnStr!, NullLogger.Instance, builder.Environment.ContentRootPath, builder.Configuration["Quartz:SchemaSqlPath"]);

    // Quartz persistent store
    builder.Services.AddQuartz(q =>
    {
        q.UsePersistentStore(s =>
        {
            s.UseProperties = true;
            s.PerformSchemaValidation = false; // remove after Quartz tables are created
            s.UsePostgres(o =>
            {
                o.ConnectionString = configuredConnStr!;
            });
            s.UseNewtonsoftJsonSerializer();
        });
        var jobKey = new JobKey("RemindersSweep");
        q.AddJob<RemindersSweepJob>(opts => opts.WithIdentity(jobKey));
        q.AddTrigger(t => t.ForJob(jobKey)
            .WithIdentity("RemindersSweep-trigger")
            .StartNow()
            .WithSimpleSchedule(x => x.WithIntervalInMinutes(5).RepeatForever()));

        var demoKey = new JobKey("DemoRefresh");
        q.AddJob<DemoRefreshJob>(opts => opts.WithIdentity(demoKey));
        q.AddTrigger(t => t.ForJob(demoKey)
            .WithIdentity("DemoRefresh-trigger")
            .WithCronSchedule("0 5 0 * * ?", x => x.InTimeZone(TimeZoneInfo.Utc)));

        var sandboxKey = new JobKey("SandboxCleanup");
        q.AddJob<SandboxCleanupJob>(opts => opts.WithIdentity(sandboxKey));
        q.AddTrigger(t => t.ForJob(sandboxKey)
            .WithIdentity("SandboxCleanup-trigger")
            .StartNow()
            .WithSimpleSchedule(x => x.WithIntervalInMinutes(1).RepeatForever()));
    });
    builder.Services.AddQuartzHostedService(opt => { opt.WaitForJobsToComplete = true; });
}

// OpenTelemetry tracing + metrics
builder.Services.AddOpenTelemetry()
    .WithTracing(t => t
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddEntityFrameworkCoreInstrumentation()
        .AddSource("MediatR")
        .AddOtlpExporter())
    .WithMetrics(m => m
        .AddAspNetCoreInstrumentation()
        .AddHttpClientInstrumentation()
        .AddRuntimeInstrumentation()
        .AddOtlpExporter());

// Identity
builder.Services.AddIdentityCore<IdentityUser>(options =>
{
    options.User.RequireUniqueEmail = true;
})
    .AddRoles<IdentityRole>()
    .AddEntityFrameworkStores<CrmDbContext>()
    .AddClaimsPrincipalFactory<TenantClaimsPrincipalFactory>()
    .AddSignInManager();

// Auth: Cookie + JWT via smart policy scheme
builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = "Smart";
    options.DefaultChallengeScheme = "Smart";
})
.AddPolicyScheme("Smart", "CookieOrJwt", o =>
{
    o.ForwardDefaultSelector = ctx =>
    {
        if (ctx.Request.Headers.TryGetValue("Authorization", out var authHeader))
        {
            var value = authHeader.ToString();
            if (!string.IsNullOrWhiteSpace(value) && value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            {
                return JwtBearerDefaults.AuthenticationScheme;
            }
        }

        return IdentityConstants.ApplicationScheme;
    };
})
.AddJwtBearer(o =>
{
    var signingKey = builder.Configuration["Jwt:Key"] ?? throw new InvalidOperationException("Jwt:Key is not configured.");
    o.TokenValidationParameters = new()
    {
        ValidIssuer = builder.Configuration["Jwt:Issuer"],
        ValidAudience = builder.Configuration["Jwt:Audience"],
        IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(signingKey)),
        ValidAlgorithms = [SecurityAlgorithms.HmacSha256],
        ClockSkew = TimeSpan.FromMinutes(1),
        ValidateIssuerSigningKey = true,
        ValidateIssuer = true,
        ValidateAudience = true
    };
    o.Events = new JwtBearerEvents { OnTokenValidated = RequestSessionValidation.ValidateTokenAsync };
})
.AddCookie(IdentityConstants.ApplicationScheme, o =>
{
    o.LoginPath = "/login";
    o.LogoutPath = "/logout";
    o.AccessDeniedPath = "/login";
    o.SlidingExpiration = true;
    o.ExpireTimeSpan = TimeSpan.FromDays(3); // tighter lifetime
    ConfigureCookie(o.Cookie, "Auth");
    o.Events.OnValidatePrincipal = RequestSessionValidation.ValidateCookieAsync;

    // API clients need a status code; the login page would look like a successful response to them.
    // The framework's own handlers already do this for endpoints it recognizes as APIs, such as SignalR hubs.
    var redirectToLogin = o.Events.OnRedirectToLogin;
    var redirectToAccessDenied = o.Events.OnRedirectToAccessDenied;
    o.Events.OnRedirectToLogin = ctx => IsApi(ctx) ? Status(ctx, StatusCodes.Status401Unauthorized) : ctx.HttpContext.IsPublicDemo() ? ToLanding(ctx) : redirectToLogin(ctx);
    o.Events.OnRedirectToAccessDenied = ctx => IsApi(ctx) ? Status(ctx, StatusCodes.Status403Forbidden) : redirectToAccessDenied(ctx);

    static bool IsApi(RedirectContext<CookieAuthenticationOptions> ctx) => ctx.Request.Path.StartsWithSegments("/api");

    static Task ToLanding(RedirectContext<CookieAuthenticationOptions> ctx)
    {
        // Someone who still has a cookie was inside, and should learn why they are not any more.
        ctx.Response.Redirect(ctx.Request.Cookies.ContainsKey(ctx.Options.Cookie.Name!) ? "/welcome?r=ended" : "/welcome");
        return Task.CompletedTask;
    }

    static Task Status(RedirectContext<CookieAuthenticationOptions> ctx, int status)
    {
        ctx.Response.StatusCode = status;
        return Task.CompletedTask;
    }
});

builder.Services.AddAuthorization(options =>
{
    // Secure API and pages via explicit [Authorize] attributes and group-level RequireAuthorization.
    options.AddPolicy("RequireAdmin", policy => policy.RequireRole("Admin"));
    options.AddPolicy(Permissions.Deals_Move, p => p.RequireRole("Admin", "Manager"));
    options.AddPolicy(Permissions.Contacts_Import, p => p.RequireRole("Admin", "Manager"));
    options.AddPolicy(Permissions.Companies_Write, p => p.RequireRole("Admin", "Manager"));
    options.AddPolicy(Permissions.Contacts_Write, p => p.RequireRole("Admin", "Manager"));
    options.AddPolicy(Permissions.Deals_Write, p => p.RequireRole("Admin", "Manager"));
    options.AddPolicy(Permissions.Activities_Write, p => p.RequireRole("Admin", "Manager"));
    options.AddPolicy(Permissions.Tasks_Write, p => p.RequireRole("Admin", "Manager"));
    options.AddPolicy(Permissions.Pipelines_Write, p => p.RequireRole("Admin", "Manager"));
    options.AddPolicy(Permissions.Attachments_Read, p => p.RequireRole("Admin", "Manager", "User"));
    options.AddPolicy(Permissions.Attachments_Write, p => p.RequireRole("Admin", "Manager"));
});

// CORS, Rate Limiter, Health
builder.Services.AddCors(o => o.AddPolicy("maui", p =>
{
    var origins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
    if (origins.Length > 0)
    {
        p.WithOrigins(origins).AllowAnyHeader().AllowAnyMethod().AllowCredentials();
    }
    else if (builder.Environment.IsDevelopment())
    {
        p.WithOrigins("http://localhost", "https://localhost", "http://127.0.0.1").AllowAnyHeader().AllowAnyMethod().AllowCredentials();
    }
}));

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    o.OnRejected = async (context, ct) =>
    {
        var response = context.HttpContext.Response;
        if (context.HttpContext.Request.Path == "/auth/sandbox")
        {
            // A visitor pressed a button and should get a page, not a bare message.
            response.Redirect("/welcome?r=wait");
            return;
        }

        response.Headers.RetryAfter = "60";
        if (!context.HttpContext.Request.Path.StartsWithSegments("/api"))
        {
            await response.WriteAsync("Too many requests. Please wait a minute and try again.", ct);
        }
    };
    // Visitors of the public demo share one account, so they are told apart by address.
    o.AddPolicy("api", ctx => PerMinute(
        ctx,
        ctx.User.GetActiveTenantId() != DemoTenant.Id && ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } userId ? userId : ctx.GetClientAddress(),
        "RateLimiting:ApiPermitLimit",
        60));

    // Sign-in and token refresh are limited by client address: account lockout alone does not stop password spraying.
    o.AddPolicy("auth", ctx => PerMinute(ctx, ctx.GetClientAddress(), "RateLimiting:AuthPermitLimit", 10));

    // Every demo workspace costs a few hundred rows, so one address cannot create them without end.
    o.AddPolicy("sandbox", ctx => Fixed(ctx, ctx.GetClientAddress(), "RateLimiting:SandboxPermitLimit", 10, TimeSpan.FromHours(1)));

    // Anyone may open the public demo. An open page holds a connection and memory until it is closed, so their number
    // is limited as well: for one address first, so that a refused page does not use up the places of all others.
    o.GlobalLimiter = PartitionedRateLimiter.CreateChained(
        PartitionedRateLimiter.Create<HttpContext, string>(ctx => ctx.IsPublicDemo()
            ? PerMinute(ctx, ctx.GetClientAddress(), "RateLimiting:DemoPermitLimit", 300)
            : RateLimitPartition.GetNoLimiter(string.Empty)),
        OpenDemoPages(ctx => ctx.GetClientAddress(), "RateLimiting:DemoOpenPagesPerAddress", 20),
        OpenDemoPages(_ => "all", "RateLimiting:DemoOpenPages", 100));

    static PartitionedRateLimiter<HttpContext> OpenDemoPages(Func<HttpContext, string> key, string limitSetting, int defaultLimit)
        => PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        {
            if (!ctx.IsPublicDemo() || !(ctx.Request.Path.StartsWithSegments("/_blazor") || ctx.Request.Path.StartsWithSegments("/hubs")))
            {
                return RateLimitPartition.GetNoLimiter(string.Empty);
            }

            var limit = ctx.RequestServices.GetRequiredService<IConfiguration>().GetValue<int?>(limitSetting) ?? defaultLimit;
            return RateLimitPartition.GetConcurrencyLimiter(key(ctx), _ => new ConcurrencyLimiterOptions { PermitLimit = limit });
        });

    static RateLimitPartition<string> PerMinute(HttpContext ctx, string key, string limitSetting, int defaultLimit)
        => Fixed(ctx, key, limitSetting, defaultLimit, TimeSpan.FromMinutes(1));

    static RateLimitPartition<string> Fixed(HttpContext ctx, string key, string limitSetting, int defaultLimit, TimeSpan window)
    {
        var limit = ctx.RequestServices.GetRequiredService<IConfiguration>().GetValue<int?>(limitSetting) ?? defaultLimit;
        return RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = window });
    }
});

var forwardedHeaders = DeploymentConfiguration.CreateForwardedHeadersOptions(builder.Configuration);
if (isDeployed && forwardedHeaders is not null)
{
    // TLS ends at the proxy, so Kestrel has no HTTPS port to discover for redirects.
    builder.Services.AddHttpsRedirection(o => o.HttpsPort = 443);
}

builder.Services
    .AddHealthChecks()
    .AddDbContextCheck<CrmDbContext>("db")
    .AddCheck<DbMigrationsHealthCheck>("db_migrations");

// Response compression
builder.Services.AddResponseCompression(options =>
{
    options.EnableForHttps = true;
    options.Providers.Add<GzipCompressionProvider>();
    options.Providers.Add<BrotliCompressionProvider>();
});

// EF-backed services
builder.Services.AddScoped<ICompanyService, EfCompanyService>();
builder.Services.AddScoped<IContactService, EfContactService>();
builder.Services.AddScoped<IDealService, EfDealService>();
builder.Services.AddScoped<IActivityService, EfActivityService>();
builder.Services.AddScoped<ITaskService, EfTaskService>();
builder.Services.AddScoped<IPipelineService, EfPipelineService>();
builder.Services.AddScoped<IDashboardService, EfDashboardService>();
builder.Services.AddSingleton<INotificationService, InMemoryNotificationService>();

// Token service
builder.Services.AddScoped<ITokenService, JwtTokenService>();

// Swagger, SignalR and notifications
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen();
builder.Services.AddSignalR();
builder.Services.AddScoped<Crm.Web.Services.NotificationsService>();
builder.Services.AddHttpClient();
builder.Services.AddScoped<Crm.Web.Services.ThemeState>();
builder.Services.AddScoped<Crm.Web.Services.MobileNavState>();
builder.Services.AddScoped<Crm.Web.Services.RecordLinks>();

var app = builder.Build();

var migrateOnly = args.Any(a => string.Equals(a, "--migrate", StringComparison.OrdinalIgnoreCase))
    || (Environment.GetEnvironmentVariable("MIGRATE")?.Contains("--migrate", StringComparison.OrdinalIgnoreCase) ?? false)
    || (Environment.GetEnvironmentVariable("MIGRATE_ARGS")?.Contains("--migrate", StringComparison.OrdinalIgnoreCase) ?? false)
    || (Environment.GetEnvironmentVariable("ASPNETCORE_ARGS")?.Contains("--migrate", StringComparison.OrdinalIgnoreCase) ?? false);

if (migrateOnly)
{
    try
    {
        using var migrateScope = app.Services.CreateScope();
        var migrateDb = migrateScope.ServiceProvider.GetRequiredService<CrmDbContext>();
        await migrateDb.Database.MigrateAsync();
        app.Logger.LogInformation("Database migrations completed successfully.");
        Environment.ExitCode = 0;
    }
    catch (Exception ex)
    {
        app.Logger.LogCritical(ex, "Database migrations failed.");
        Environment.ExitCode = 1;
    }

    return;
}

// First in the pipeline: everything below relies on the real client address and scheme.
if (forwardedHeaders is not null)
{
    app.UseForwardedHeaders(forwardedHeaders);
}

app.UseExceptionHandler(appBuilder =>
{
    appBuilder.Run(async ctx =>
    {
        var feature = ctx.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>();
        var ex = feature?.Error;
        if (ex is null) return;

        var logger = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("ExceptionHandler");

        var status = StatusCodes.Status500InternalServerError;
        var title = "Server error";
        var detail = "An unexpected error occurred.";

        if (ex is Crm.Infrastructure.Files.AttachmentStorageException a)
        {
            status = a.StatusCode;
            title = status switch
            {
                StatusCodes.Status413PayloadTooLarge => "Payload Too Large",
                StatusCodes.Status415UnsupportedMediaType => "Unsupported Media Type",
                _ => "Bad Request"
            };
            detail = a.Message;
            logger.LogWarning(ex, "Attachment storage rejected request.");
        }
        else if (ex is PermissionDeniedException p)
        {
            status = p.IsAuthenticated ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized;
            title = status == StatusCodes.Status401Unauthorized ? "Unauthorized" : "Forbidden";
            detail = status == StatusCodes.Status401Unauthorized
                ? "Authentication is required to access this resource."
                : "You do not have permission to perform this action.";
            logger.LogWarning(ex, "Permission denied for policy {Policy}.", p.Policy);
        }
        else if (ex is SandboxLimitException)
        {
            status = StatusCodes.Status409Conflict;
            title = "Demo limit reached";
            detail = ex.Message;
            logger.LogInformation("Demo workspace limit: {Reason}", ex.Message);
        }
        else if (ex is TenantIsolationException or FluentValidation.ValidationException)
        {
            status = StatusCodes.Status400BadRequest;
            title = "Bad Request";
            detail = ex.Message;
            logger.LogWarning("Rejected request: {Reason}", ex.Message);
        }
        else if (ex is KeyNotFoundException)
        {
            status = StatusCodes.Status404NotFound;
            title = "Not Found";
            detail = "The requested resource was not found.";
        }
        else if (ex is DbUpdateConcurrencyException)
        {
            status = StatusCodes.Status409Conflict;
            title = "Conflict";
            detail = "The record was changed by someone else. Reload it and try again.";
        }
        else if (ex is BadHttpRequestException bad)
        {
            status = bad.StatusCode;
            title = "Bad Request";
            detail = "The request could not be read.";
        }
        else if (ex is UnauthorizedAccessException)
        {
            var isAuthenticated = ctx.User?.Identity?.IsAuthenticated == true;
            status = isAuthenticated ? StatusCodes.Status403Forbidden : StatusCodes.Status401Unauthorized;
            title = status == StatusCodes.Status401Unauthorized ? "Unauthorized" : "Forbidden";
            detail = status == StatusCodes.Status401Unauthorized
                ? "Authentication is required to access this resource."
                : "You do not have permission to perform this action.";
            logger.LogWarning(ex, "Unauthorized access.");
        }
        else
        {
            logger.LogError(ex, "Unhandled exception.");
        }

        ctx.Response.StatusCode = status;
        if (!ctx.Response.HasStarted)
        {
            ctx.Response.ContentType = "application/problem+json";
            var problem = new ProblemDetails
            {
                Status = status,
                Title = title,
                Detail = detail,
                Type = $"https://httpstatuses.com/{status}"
            };
            await ctx.Response.WriteAsJsonAsync(problem);
        }
    });
});

app.UseStatusCodePages(async context =>
{
    var ctx = context.HttpContext;
    if (ctx.Response.HasStarted)
    {
        return;
    }

    var isApi = ctx.Request.Path.StartsWithSegments("/api") ||
                (ctx.Request.Headers.TryGetValue("Accept", out var accept) &&
                 accept.Any(h => h is not null && h.Contains("application/json", StringComparison.OrdinalIgnoreCase)));

    if (!isApi)
    {
        return;
    }

    var status = ctx.Response.StatusCode;
    if (status < 400)
    {
        return;
    }

    ctx.Response.ContentType = "application/problem+json";
    var title = status switch
    {
        StatusCodes.Status401Unauthorized => "Unauthorized",
        StatusCodes.Status403Forbidden => "Forbidden",
        StatusCodes.Status404NotFound => "Not Found",
        _ => "Error"
    };
    var detail = status switch
    {
        StatusCodes.Status401Unauthorized => "Authentication is required to access this resource.",
        StatusCodes.Status403Forbidden => "You do not have permission to perform this action.",
        StatusCodes.Status404NotFound => "The requested resource was not found.",
        _ => "An error occurred."
    };

    var problem = new ProblemDetails
    {
        Status = status,
        Title = title,
        Detail = detail,
        Type = $"https://httpstatuses.com/{status}"
    };

    await ctx.Response.WriteAsJsonAsync(problem);
});

// Security headers
app.Use(async (ctx, next) =>
{
    ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
    ctx.Response.Headers["X-Frame-Options"] = "DENY";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    // CSP tightened: no inline scripts. Static assets are external files.
    // In Development allow localhost http/ws for dev tooling.
    var csp = "default-src 'self'; img-src 'self' data: blob:; style-src 'self' 'unsafe-inline'; font-src 'self'; script-src 'self'; connect-src 'self'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
    if (ctx.RequestServices.GetRequiredService<IHostEnvironment>().IsDevelopment())
    {
        csp = csp.Replace("connect-src 'self'", "connect-src 'self' http://localhost:* ws://localhost:*");
    }
    ctx.Response.Headers["Content-Security-Policy"] = csp;
    await next();
});

// Apply migrations and seed identity + demo data
{
    using var scope = app.Services.CreateScope();
    var db = scope.ServiceProvider.GetRequiredService<CrmDbContext>();
    var autoMigrateFlag = builder.Configuration.GetValue<bool?>("Database:AutoMigrate");
    var autoMigrate = app.Environment.IsDevelopment() || app.Environment.IsEnvironment("Testing") || autoMigrateFlag == true;
    var schemaReady = true;

    if (db.Database.IsInMemory())
    {
        if (autoMigrate)
        {
            await db.Database.EnsureCreatedAsync();
        }
    }
    else if (autoMigrate)
    {
        await db.Database.MigrateAsync();
    }
    else
    {
        if (!await db.Database.CanConnectAsync())
        {
            schemaReady = false;
            app.Logger.LogWarning("Database connection failed and auto-migrate is disabled. Readiness will report unhealthy.");
        }
        else
        {
            var pending = await db.Database.GetPendingMigrationsAsync();
            if (pending.Any())
            {
                schemaReady = false;
                app.Logger.LogWarning("Database schema is out of date and auto-migrate is disabled. Pending migrations: {Migrations}", string.Join(", ", pending));
            }
        }
    }

    if (!app.Environment.IsEnvironment("Testing") && schemaReady)
    {
        await EnsureDataProtectionSchemaAsync(configuredConnStr!, app.Logger);
        await IdentitySeeder.SeedAsync(app.Services, builder.Configuration);

        var demoDataEnabled = builder.Configuration.GetValue<bool?>("Seed:DemoData") ?? app.Environment.IsDevelopment();
        if (demoDataEnabled)
        {
            await DemoDataSeeder.SeedAsync(scope.ServiceProvider);
        }

        if (app.Services.GetRequiredService<IOptions<DemoOptions>>().Value.Enabled)
        {
            await PublicDemo.RefreshAsync(app.Services, DateTime.UtcNow);
        }
        else
        {
            // Switching the demo off also ends the visits that are still open.
            await PublicDemo.EndSessionsAsync(db, DateTime.UtcNow);
        }

        // Workspaces that ran out while the application was down, or all of them when they are no longer offered.
        await scope.ServiceProvider.GetRequiredService<SandboxWorkspaceService>()
            .CleanUpAsync(everything: !app.Services.GetRequiredService<IOptions<DemoOptions>>().Value.OffersSandbox);

        // Keeping post-build ensure as no-op if already created
        try
        {
            await EnsureQuartzSchemaAsync(configuredConnStr!, app.Logger, app.Environment.ContentRootPath, builder.Configuration["Quartz:SchemaSqlPath"]);
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning(ex, "Quartz schema check/apply failed. Scheduler may fail if tables are missing.");
        }
    }
}

// Configure the HTTP request pipeline.
if (isDeployed)
{
    app.UseHsts();
}

if (!app.Environment.IsEnvironment(DeploymentConfiguration.TestingEnvironment))
{
    // Container and proxy probes call the health endpoints over plain HTTP.
    app.UseWhen(ctx => !IsHealthProbe(ctx), branch => branch.UseHttpsRedirection());
}

app.UseSerilogRequestLogging();

// Compression
app.UseResponseCompression();

// Uploads used to live in wwwroot/uploads. Never serve what an older installation may have left there.
app.UseWhen(ctx => ctx.Request.Path.StartsWithSegments("/uploads"), branch => branch.Run(ctx =>
{
    ctx.Response.StatusCode = StatusCodes.Status404NotFound;
    return Task.CompletedTask;
}));

app.UseWhen(ctx => !IsHealthProbe(ctx), branch => branch.UseMiddleware<TenantResolutionMiddleware>());

// Ensure static files (wwwroot) are served, including css/site.css
app.UseStaticFiles();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseCors();

app.UseAuthentication();
app.UseMiddleware<TenantClaimGuardMiddleware>();

// The limit of open demo pages counts running requests. A page on long polling has none between two polls, so the
// demo accepts WebSockets only.
app.UseWhen(ctx => ctx.IsPublicDemo() && IsPageConnection(ctx.Request.Path) && !ctx.Request.Headers.Upgrade.ToString().Equals("websocket", StringComparison.OrdinalIgnoreCase), branch => branch.Run(ctx =>
{
    ctx.Response.StatusCode = StatusCodes.Status400BadRequest;
    return Task.CompletedTask;
}));
app.UseRateLimiter();
app.UseAuthorization();

// Consistent ProblemDetails for auth failures on API endpoints
app.UseStatusCodePages(async statusContext =>
{
    var http = statusContext.HttpContext;
    if (!http.Request.Path.StartsWithSegments("/api")) return;

    var status = http.Response.StatusCode;
    if (status is not (StatusCodes.Status401Unauthorized or StatusCodes.Status403Forbidden)) return;

    http.Response.ContentType = "application/problem+json";
    var problem = new ProblemDetails
    {
        Status = status,
        Title = status == StatusCodes.Status401Unauthorized ? "Unauthorized" : "Forbidden",
        Detail = status == StatusCodes.Status401Unauthorized
            ? "Authentication is required to access this resource."
            : "You do not have permission to perform this action.",
        Type = $"https://httpstatuses.com/{status}"
    };
    await http.Response.WriteAsJsonAsync(problem);
});

app.UseAntiforgery();

// Login (HTML form) endpoint — cookie sign-in
app.MapPost("/auth/login", async (HttpContext ctx, IAntiforgery antiforgery, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, ITenantContextAccessor tenantContextAccessor, IUserTenantMembership membership, UserSessionService sessions) =>
{
    try
    {
        await antiforgery.ValidateRequestAsync(ctx);
    }
    catch (AntiforgeryValidationException)
    {
        return Results.BadRequest("Invalid request. Please refresh the page and try again.");
    }

    var form = await ctx.Request.ReadFormAsync();
    var remember = string.Equals(form["RememberMe"].ToString(), "on", StringComparison.OrdinalIgnoreCase) || string.Equals(form["RememberMe"].ToString(), "true", StringComparison.OrdinalIgnoreCase);

    var user = await CheckCredentialsAsync(users, signIn, form["Email"].ToString(), form["Password"].ToString());
    if (user is null)
    {
        return Results.Redirect("/login?e=1");
    }

    var tenantContext = tenantContextAccessor.Current;
    if (tenantContext is null)
    {
        return Results.BadRequest("Tenant could not be resolved.");
    }

    if (!await membership.IsMemberAsync(user.Id, tenantContext.TenantId, ctx.RequestAborted))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    await StartWebSessionAsync(ctx, user, tenantContext, new AuthenticationProperties { IsPersistent = remember }, signIn, sessions);
    return Results.Redirect("/");
}).AllowAnonymous().RequireRateLimiting("auth"); // Form posts include antiforgery token from the page

// Entry to the public demo: a session of its own for every visitor, without a password and only on the demo host
app.MapPost("/auth/demo", async (HttpContext ctx, IAntiforgery antiforgery, UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, UserSessionService sessions, SandboxWorkspaceService workspaces, CrmDbContext db) =>
{
    // The tenant of the host: a visitor who comes from a workspace of their own has another active one.
    if (!ctx.IsPublicDemo() || ctx.Items[TenantContextKeys.Context] is not TenantContext tenantContext)
    {
        return Results.NotFound();
    }

    try
    {
        await antiforgery.ValidateRequestAsync(ctx);
    }
    catch (AntiforgeryValidationException)
    {
        return Results.BadRequest("Invalid request. Please refresh the page and try again.");
    }

    if (await users.FindByIdAsync(DemoTenant.VisitorId.ToString()) is not { } visitor)
    {
        return Results.NotFound();
    }

    await EndWorkspaceAsync(ctx, workspaces);

    // Visitors rarely sign out, so their sessions are removed as soon as the cookies have expired.
    var now = DateTimeOffset.UtcNow;
    await PublicDemo.EndSessionsAsync(db, now.UtcDateTime - DemoTenant.SessionLifetime, ctx.RequestAborted);
    var properties = new AuthenticationProperties { IsPersistent = false, AllowRefresh = false, ExpiresUtc = now + DemoTenant.SessionLifetime };
    await StartWebSessionAsync(ctx, visitor, tenantContext, properties, signIn, sessions);
    return Results.Redirect("/");
}).AllowAnonymous().RequireRateLimiting("auth");

// Entry to the interactive demo: a temporary workspace that only this visitor can use
app.MapPost("/auth/sandbox", async (HttpContext ctx, IAntiforgery antiforgery, SignInManager<IdentityUser> signIn, UserSessionService sessions, SandboxWorkspaceService workspaces, IOptions<DemoOptions> demo) =>
{
    if (!ctx.IsPublicDemo() || !demo.Value.OffersSandbox)
    {
        return Results.NotFound();
    }

    try
    {
        await antiforgery.ValidateRequestAsync(ctx);
    }
    catch (AntiforgeryValidationException)
    {
        return Results.BadRequest("Invalid request. Please refresh the page and try again.");
    }

    // The form carries one wish and nothing else: to replace the current workspace. Who the visitor is and which
    // workspace they get is decided here.
    var form = await ctx.Request.ReadFormAsync();
    if (ctx.User.HasClaim(c => c.Type == TenantClaims.SandboxExpires) && form["fresh"] != "1")
    {
        return Results.Redirect("/");
    }

    var start = await workspaces.StartAsync(ctx.GetClientKey(), CurrentWorkspace(ctx), ctx.RequestAborted);
    if (!start.Succeeded)
    {
        return Results.Redirect(start.Refusal == SandboxRefusal.Full ? "/welcome?r=full" : "/welcome?r=many");
    }

    var properties = new AuthenticationProperties { IsPersistent = false, AllowRefresh = false, ExpiresUtc = new DateTimeOffset(start.ExpiresAtUtc) };
    await StartWebSessionAsync(ctx, start.Visitor, start.Tenant, properties, signIn, sessions);
    return Results.Redirect("/");
}).AllowAnonymous().RequireRateLimiting("sandbox");

// Logout (HTML form) endpoint — cookie sign-out
app.MapPost("/auth/logout", async (HttpContext ctx, IAntiforgery antiforgery, SignInManager<IdentityUser> signIn, UserSessionService sessions, SandboxWorkspaceService workspaces) =>
{
    try
    {
        await antiforgery.ValidateRequestAsync(ctx);
    }
    catch (AntiforgeryValidationException)
    {
        return Results.BadRequest("Invalid request. Please refresh the page and try again.");
    }

    if (UserSessionService.GetSessionId(ctx.User) is Guid sessionId)
    {
        // Deleting the cookie is not enough: other tabs and copies of it belong to the same session.
        await sessions.RevokeAsync(sessionId, ctx.Connection.RemoteIpAddress?.ToString());
    }

    await EndWorkspaceAsync(ctx, workspaces);
    await signIn.SignOutAsync();
    return Results.Redirect(ctx.IsPublicDemo() ? "/welcome" : "/login");
}).AllowAnonymous();

// Login endpoint (JWT for API clients)
app.MapPost("/api/auth/login", async (
    LoginRequest req,
    UserManager<IdentityUser> users,
    SignInManager<IdentityUser> signIn,
    ITokenService tokens,
    ITenantContextAccessor tenantContextAccessor,
    IUserTenantMembership membership,
    UserSessionService sessions,
    CrmDbContext db,
    HttpContext ctx) =>
{
    var user = await CheckCredentialsAsync(users, signIn, req.UserName, req.Password);
    if (user is null)
    {
        return Results.Unauthorized();
    }

    var tenantContext = tenantContextAccessor.Current;
    if (tenantContext is null)
    {
        return Results.BadRequest("Tenant could not be resolved.");
    }

    if (!await membership.IsMemberAsync(user.Id, tenantContext.TenantId, ctx.RequestAborted))
    {
        return Results.StatusCode(StatusCodes.Status403Forbidden);
    }

    var sessionId = await sessions.StartAsync(user, tenantContext.TenantId, ctx.RequestAborted);
    var res = tokens.CreateToken(user.Id, user.UserName!, tenantContext.TenantId, tenantContext.TenantSlug, await users.GetRolesAsync(user), sessionId);
    db.RefreshTokens.Add(NewRefreshToken(res, user.Id, tenantContext.TenantId, sessionId, ctx));
    await db.SaveChangesAsync();
    return Results.Ok(res);
}).AllowAnonymous().RequireRateLimiting("auth");

// Refresh endpoint
app.MapPost("/api/auth/refresh", async (
    RefreshRequest req,
    UserManager<IdentityUser> users,
    ITokenService tokens,
    ITenantContextAccessor tenantContextAccessor,
    UserSessionService sessions,
    CrmDbContext db,
    HttpContext ctx) =>
{
    var tenantContext = tenantContextAccessor.Current;
    if (tenantContext is null || string.IsNullOrWhiteSpace(req.RefreshToken))
    {
        return Results.Unauthorized();
    }

    var hash = JwtTokenService.HashRefresh(req.RefreshToken);
    var existing = await db.RefreshTokens.AsNoTracking().FirstOrDefaultAsync(r => r.TokenHash == hash && r.TenantId == tenantContext.TenantId);
    if (existing is null)
    {
        return Results.Unauthorized();
    }

    if (existing.IsRevoked)
    {
        // A rotated token came back: one of its holders stole it, so end that session, with its access tokens.
        await sessions.RevokeAsync(existing.SessionId, ctx.Connection.RemoteIpAddress?.ToString());
        return Results.Unauthorized();
    }

    if (existing.ExpiresAtUtc < DateTime.UtcNow)
    {
        return Results.Unauthorized();
    }

    var user = await sessions.GetActiveUserAsync(existing.SessionId, existing.UserId, existing.TenantId, ctx.RequestAborted);
    if (user is null)
    {
        return Results.Unauthorized();
    }

    var newToken = tokens.CreateToken(user.Id, user.UserName!, existing.TenantId, tenantContext.TenantSlug, await users.GetRolesAsync(user), existing.SessionId);

    await using var tx = db.Database.IsInMemory() ? null : await db.Database.BeginTransactionAsync();
    if (!await TryRotateAsync(db, existing.Id, JwtTokenService.HashRefresh(newToken.RefreshToken), ctx))
    {
        // Another request used the same token in the meantime: only one of them may continue the session.
        await sessions.RevokeAsync(existing.SessionId, ctx.Connection.RemoteIpAddress?.ToString());
        if (tx is not null)
        {
            await tx.CommitAsync();
        }

        return Results.Unauthorized();
    }

    db.RefreshTokens.Add(NewRefreshToken(newToken, user.Id, existing.TenantId, existing.SessionId, ctx));
    await db.SaveChangesAsync();
    if (tx is not null)
    {
        await tx.CommitAsync();
    }

    return Results.Ok(newToken);
}).AllowAnonymous().RequireRateLimiting("auth");

// Logout endpoint: ends the session of the presented token, not the user's other devices
app.MapPost("/api/auth/logout", async (LogoutRequest req, UserSessionService sessions, SandboxWorkspaceService workspaces, HttpContext ctx) =>
{
    if (UserSessionService.GetSessionId(ctx.User) is not Guid sessionId)
    {
        return Results.Unauthorized();
    }

    await sessions.RevokeAsync(sessionId, ctx.Connection.RemoteIpAddress?.ToString());
    await EndWorkspaceAsync(ctx, workspaces);
    return Results.NoContent();
}).RequireAuthorization();

if (app.Environment.IsEnvironment("Testing"))
{
    app.MapGet("/_test/claims", (HttpContext ctx) =>
            Results.Ok(ctx.User.Claims.Select(c => new { c.Type, c.Value })))
        .RequireAuthorization();
}

// Protected API group using MediatR
var api = app.MapGroup("/api").RequireAuthorization().RequireCors("maui").RequireRateLimiting("api");
if (!app.Environment.IsEnvironment("Testing"))
{
    api.WithApiVersionSet(app.NewApiVersionSet().HasApiVersion(new ApiVersion(1, 0)).Build()).MapToApiVersion(new ApiVersion(1, 0));
}

// Protected data is neither cached on the server nor kept by browsers and proxies.
api.AddEndpointFilter(async (context, next) =>
{
    context.HttpContext.Response.Headers.CacheControl = "private, no-store";
    return await next(context);
});

api.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
api.MapHealthChecks("/health/ready").AllowAnonymous();

// Unified search across Companies, Contacts, Deals (FTS on Postgres)
api.MapGet("/search", async (
    [FromQuery] string? q,
    CrmDbContext db,
    IMemoryCache cache,
    ITenantProvider tenantProvider,
    CancellationToken ct) =>
{
    var query = (q ?? string.Empty).Trim();
    if (string.IsNullOrWhiteSpace(query))
    {
        return Results.Ok(new SearchGroupResultDto(
            Array.Empty<SearchResultDto>(),
            Array.Empty<SearchResultDto>(),
            Array.Empty<SearchResultDto>()));
    }

    var tenantId = tenantProvider.TenantId;
    var cacheKey = $"search:{tenantId}:{query.ToLowerInvariant()}";
    if (cache.TryGetValue<SearchGroupResultDto>(cacheKey, out var cached) && cached is not null)
    {
        return Results.Ok(cached);
    }

    const int maxPerGroup = 8;
    var pattern = $"%{query}%";
    var isNpgsql = db.Database.ProviderName?.Contains("Npgsql", StringComparison.OrdinalIgnoreCase) == true;

    IQueryable<Company> companyQuery = db.Companies.AsNoTracking().Where(c => c.TenantId == tenantId);
    IQueryable<Contact> contactQuery = db.Contacts.AsNoTracking().Where(c => c.TenantId == tenantId);
    IQueryable<Deal> dealQuery = db.Deals.AsNoTracking().Where(d => d.TenantId == tenantId);

    if (isNpgsql)
    {
        companyQuery = companyQuery.Where(c =>
            EF.Functions.ILike(c.Name, pattern)
            || (c.Industry != null && EF.Functions.ILike(c.Industry, pattern))
            || (c.Address != null && EF.Functions.ILike(c.Address, pattern)));

        contactQuery = contactQuery.Where(c =>
            EF.Functions.ILike(c.FirstName + " " + c.LastName, pattern)
            || (c.Email != null && EF.Functions.ILike(c.Email, pattern))
            || (c.Phone != null && EF.Functions.ILike(c.Phone, pattern)));

        dealQuery = dealQuery.Where(d =>
            EF.Functions.ILike(d.Title, pattern)
            || (d.Currency != null && EF.Functions.ILike(d.Currency, pattern)));
    }
    else
    {
        companyQuery = companyQuery.Where(c =>
            EF.Functions.Like(c.Name, pattern)
            || (c.Industry != null && EF.Functions.Like(c.Industry, pattern))
            || (c.Address != null && EF.Functions.Like(c.Address, pattern)));

        contactQuery = contactQuery.Where(c =>
            EF.Functions.Like(c.FirstName + " " + c.LastName, pattern)
            || (c.Email != null && EF.Functions.Like(c.Email, pattern))
            || (c.Phone != null && EF.Functions.Like(c.Phone, pattern)));

        dealQuery = dealQuery.Where(d =>
            EF.Functions.Like(d.Title, pattern)
            || (d.Currency != null && EF.Functions.Like(d.Currency, pattern)));
    }

    var companies = await companyQuery
        .OrderBy(c => c.Name)
        .Take(maxPerGroup)
        .Select(c => new SearchResultDto("company", c.Id, c.Name, c.Industry ?? c.Address, 1d, $"/companies/{c.Id}"))
        .ToListAsync(ct);

    var contacts = await contactQuery
        .OrderBy(c => c.LastName).ThenBy(c => c.FirstName)
        .Take(maxPerGroup)
        .Select(c => new SearchResultDto("contact", c.Id, c.FirstName + " " + c.LastName, c.Email ?? c.Phone, 1d, $"/contacts/{c.Id}"))
        .ToListAsync(ct);

    var deals = await dealQuery
        .OrderBy(d => d.Title)
        .Take(maxPerGroup)
        .Select(d => new SearchResultDto("deal", d.Id, d.Title, Crm.UI.Components.Money.Format(d.Amount, d.Currency), 1d, $"/deals/{d.Id}"))
        .ToListAsync(ct);

    var grouped = new SearchGroupResultDto(companies, contacts, deals);

    cache.Set(cacheKey, grouped, new MemoryCacheEntryOptions
    {
        AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(60)
    });

    return Results.Ok(grouped);
});

api.MapPost("/companies", async ([FromBody] CreateCompany cmd, [FromServices] IMediator m) => Results.Ok(await m.Send(cmd)));
api.MapPut("/companies/{id:guid}", async (Guid id, [FromBody] UpdateCompany cmd, [FromServices] IMediator m) => Results.Ok(await m.Send(cmd with { Id = id })));
api.MapDelete("/companies/{id:guid}", async (Guid id, [FromServices] IMediator m) => Results.Ok(await m.Send(new DeleteCompany(id))));

api.MapPost("/contacts", async ([FromBody] CreateContact cmd, [FromServices] IMediator m) => Results.Ok(await m.Send(cmd)));
api.MapPut("/contacts/{id:guid}", async (Guid id, [FromBody] UpdateContact cmd, [FromServices] IMediator m) => Results.Ok(await m.Send(cmd with { Id = id })));
api.MapDelete("/contacts/{id:guid}", async (Guid id, [FromServices] IMediator m) => Results.Ok(await m.Send(new DeleteContact(id))));

api.MapPost("/deals", async ([FromBody] CreateDeal cmd, [FromServices] IMediator m) => Results.Ok(await m.Send(cmd)));
api.MapPut("/deals/{id:guid}", async (Guid id, [FromBody] UpdateDeal cmd, [FromServices] IMediator m) => Results.Ok(await m.Send(cmd with { Id = id })));
api.MapDelete("/deals/{id:guid}", async (Guid id, [FromServices] IMediator m) => Results.Ok(await m.Send(new DeleteDeal(id))));

api.MapPost("/activities", async ([FromBody] CreateActivity cmd, [FromServices] IMediator m) => Results.Ok(await m.Send(cmd)));
api.MapPut("/activities/{id:guid}", async (Guid id, [FromBody] UpdateActivity cmd, [FromServices] IMediator m) => Results.Ok(await m.Send(cmd with { Id = id })));
api.MapDelete("/activities/{id:guid}", async (Guid id, [FromServices] IMediator m) => Results.Ok(await m.Send(new DeleteActivity(id))));

api.MapPost("/tasks", async ([FromBody] CreateTask cmd, [FromServices] IMediator m) => Results.Ok(await m.Send(cmd)));
api.MapPut("/tasks/{id:guid}", async (Guid id, [FromBody] UpdateTask cmd, [FromServices] IMediator m) => Results.Ok(await m.Send(cmd with { Id = id })));
api.MapDelete("/tasks/{id:guid}", async (Guid id, [FromServices] IMediator m) => Results.Ok(await m.Send(new DeleteTask(id))));

// Search + filter + sort + paging
api.MapGet("/companies", async (
    [AsParameters] PagedRequest request,
    [FromQuery] string? industry,
    [FromServices] ICompanyService companies,
    CancellationToken ct) =>
{
    var res = await companies.SearchAsync(request, industry, ct);
    return Results.Ok(res);
});

// Distinct industries for filter menu
api.MapGet("/companies/industries", async (
    [FromQuery] string? search,
    CrmDbContext db) =>
{
    IQueryable<Crm.Domain.Entities.Company> q = db.Companies.AsNoTracking();
    if (!string.IsNullOrWhiteSpace(search))
    {
        var s = search.Trim();
        q = q.Where(c =>
            EF.Functions.Like(c.Name, $"%{s}%") ||
            (c.Industry != null && EF.Functions.Like(c.Industry, $"%{s}%")) ||
            (c.Address != null && EF.Functions.Like(c.Address, $"%{s}%"))
        );
    }

    var list = await q.Where(c => c.Industry != null && c.Industry != "")
        .Select(c => c.Industry!)
        .Distinct()
        .OrderBy(x => x)
        .ToListAsync();

    return Results.Ok(list);
});

// Attachments download
app.MapGet("/attachments/{id:guid}", async (Guid id, HttpContext ctx, CrmDbContext db, IAttachmentService svc, IOptions<Crm.Infrastructure.Files.AttachmentStorageOptions> options) =>
{
    var entity = await db.Attachments.AsNoTracking().FirstOrDefaultAsync(a => a.Id == id);
    if (entity is null) return Results.NotFound();
    var stream = await svc.OpenReadAsync(id);
    var contentType = string.IsNullOrWhiteSpace(entity.ContentType) ? "application/octet-stream" : entity.ContentType;
    var maxName = options.Value.MaxFileNameLength > 0 ? options.Value.MaxFileNameLength : 120;
    var rawName = string.IsNullOrWhiteSpace(entity.FileName) ? id.ToString() : entity.FileName;
    var fileName = Crm.Infrastructure.Files.LocalFileStorage.SanitizeFileName(rawName, maxName);
    ctx.Response.Headers.CacheControl = "private, no-store";
    return Results.Stream(stream, contentType: contentType, fileDownloadName: fileName);
}).RequireAuthorization(Permissions.Attachments_Read).RequireRateLimiting("api");

// Health endpoints (readiness)
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready").AllowAnonymous();

// SignalR hub
app.MapHub<NotificationsHub>("/hubs/notifications", o => o.CloseOnAuthenticationExpiration = true);

// Test notification endpoint (dev only)
if (app.Environment.IsDevelopment())
{
    app.MapPost("/api/dev/notify", async (INotificationService notifications, ITenantProvider tenant, string? message, string? severity) =>
    {
        await notifications.PublishAsync(tenant.TenantId, null, "CRM", message ?? "Test notification", severity ?? "Info");
        return Results.Ok(new { message = "Notification sent" });
    }).RequireAuthorization("RequireAdmin");
}

// Ensure static web assets endpoints are anonymous
app.MapStaticAssets().AllowAnonymous();
app.MapRazorComponents<App>()
    .AddInteractiveServerRenderMode();

app.Run();

void ConfigureCookie(CookieBuilder cookie, string name)
{
    cookie.HttpOnly = true;
    cookie.SameSite = SameSiteMode.Strict;
    cookie.Path = "/";
    if (isDeployed)
    {
        // The __Host- prefix makes browsers require Secure and bind the cookie to this exact host, so one
        // tenant's subdomain cannot set or receive another's session.
        cookie.Name = $"__Host-BlazorCrm.{name}";
        cookie.SecurePolicy = CookieSecurePolicy.Always;
    }
    else
    {
        cookie.Name = $"BlazorCrm.{name}";
        cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
    }
}

static bool IsPageConnection(PathString path)
    => (path.StartsWithSegments("/_blazor", out var rest) || path.StartsWithSegments("/hubs/notifications", out rest)) && rest.Value is null or "" or "/";

static bool IsHealthProbe(HttpContext ctx)
    => ctx.Request.Path.StartsWithSegments("/health") || ctx.Request.Path.StartsWithSegments("/api/health");

// Leaving a temporary demo workspace deletes it. For every other user this does nothing.
static async Task EndWorkspaceAsync(HttpContext ctx, SandboxWorkspaceService workspaces)
{
    if (CurrentWorkspace(ctx) is { } workspace)
    {
        await workspaces.EndAsync(workspace.TenantId, workspace.UserId);
    }
}

// The session check of this request has found it in the database.
static (Guid TenantId, string UserId)? CurrentWorkspace(HttpContext ctx)
    => ctx.User.HasClaim(c => c.Type == TenantClaims.SandboxExpires)
        && ctx.User.GetActiveTenantId() is Guid tenantId
        && ctx.User.FindFirstValue(ClaimTypes.NameIdentifier) is { } userId
        ? (tenantId, userId)
        : null;

static async Task StartWebSessionAsync(HttpContext ctx, IdentityUser user, TenantContext tenant, AuthenticationProperties properties, SignInManager<IdentityUser> signIn, UserSessionService sessions)
{
    if (UserSessionService.GetSessionId(ctx.User) is Guid replaced)
    {
        // The new cookie replaces this session, so a later sign-out could no longer reach it.
        await sessions.RevokeAsync(replaced, ctx.Connection.RemoteIpAddress?.ToString());
    }

    var claims = new List<Claim>
    {
        new(TenantClaims.TenantId, tenant.TenantId.ToString()),
        new(TenantClaims.TenantSlug, tenant.TenantSlug),
        new(UserSessionService.SessionClaim, (await sessions.StartAsync(user, tenant.TenantId, ctx.RequestAborted)).ToString())
    };

    if (!string.IsNullOrWhiteSpace(tenant.TenantName))
    {
        claims.Add(new(TenantClaims.TenantName, tenant.TenantName));
    }

    await signIn.SignInWithClaimsAsync(user, properties, claims);
}

static async Task<IdentityUser?> CheckCredentialsAsync(UserManager<IdentityUser> users, SignInManager<IdentityUser> signIn, string? userName, string? password)
{
    if (string.IsNullOrWhiteSpace(userName) || string.IsNullOrWhiteSpace(password))
    {
        return null;
    }

    var user = await users.FindByEmailAsync(userName) ?? await users.FindByNameAsync(userName);
    return user is not null && (await signIn.CheckPasswordSignInAsync(user, password, lockoutOnFailure: true)).Succeeded ? user : null;
}

static RefreshToken NewRefreshToken(LoginResponse token, string userId, Guid tenantId, Guid sessionId, HttpContext ctx) => new()
{
    Id = Guid.NewGuid(),
    UserId = userId,
    TenantId = tenantId,
    SessionId = sessionId,
    TokenHash = JwtTokenService.HashRefresh(token.RefreshToken),
    ExpiresAtUtc = DateTime.UtcNow.AddDays(14),
    CreatedAtUtc = DateTime.UtcNow,
    CreatedByIp = ctx.Connection.RemoteIpAddress?.ToString(),
    UserAgent = ctx.Request.Headers.UserAgent.ToString()
};

// Uses up a refresh token. The database decides, so of several concurrent callers only one succeeds.
static async Task<bool> TryRotateAsync(CrmDbContext db, Guid tokenId, string replacedByHash, HttpContext ctx)
{
    var active = db.RefreshTokens.Where(r => r.Id == tokenId && !r.IsRevoked);
    var now = DateTime.UtcNow;
    var ip = ctx.Connection.RemoteIpAddress?.ToString();
    if (!db.Database.IsInMemory())
    {
        return await active.ExecuteUpdateAsync(s => s
            .SetProperty(x => x.IsRevoked, true)
            .SetProperty(x => x.RevokedAtUtc, now)
            .SetProperty(x => x.RevokedByIp, ip)
            .SetProperty(x => x.ReplacedByHash, replacedByHash)) == 1;
    }

    if (await active.AsTracking().FirstOrDefaultAsync() is not { } token)
    {
        return false;
    }

    token.IsRevoked = true;
    token.RevokedAtUtc = now;
    token.RevokedByIp = ip;
    token.ReplacedByHash = replacedByHash;
    await db.SaveChangesAsync();
    return true;
}

static async Task EnsureQuartzSchemaAsync(string connStr, Microsoft.Extensions.Logging.ILogger logger, string contentRoot, string? configuredPath)
{
    if (string.IsNullOrWhiteSpace(connStr))
    {
        return;
    }

    await using var conn = new Npgsql.NpgsqlConnection(connStr);
    await conn.OpenAsync();

    await using (var cmd = new Npgsql.NpgsqlCommand("SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'qrtz_job_details'", conn))
    {
        var exists = await cmd.ExecuteScalarAsync();
        if (exists is not null)
        {
            logger.LogInformation("Quartz tables exist.");
            return;
        }
    }

    var candidates = new List<string>();
    if (!string.IsNullOrWhiteSpace(configuredPath))
    {
        candidates.Add(configuredPath);
    }

    candidates.Add(Path.Combine(contentRoot, "sql", "quartz_postgres.sql"));
    candidates.Add(Path.Combine(contentRoot, "quartz_postgres.sql"));

    var scriptPath = candidates.FirstOrDefault(File.Exists);
    if (scriptPath is null)
    {
        logger.LogWarning("Quartz tables missing and no SQL script found. Place official Quartz PostgreSQL schema at one of: {Paths}", string.Join(", ", candidates));
        return;
    }

    logger.LogInformation("Applying Quartz schema from {Path}...", scriptPath);
    var sql = await File.ReadAllTextAsync(scriptPath);

    await using var tx = await conn.BeginTransactionAsync();
    await using (var apply = new Npgsql.NpgsqlCommand(sql, conn, (Npgsql.NpgsqlTransaction)tx))
    {
        await apply.ExecuteNonQueryAsync();
    }

    await tx.CommitAsync();
    logger.LogInformation("Quartz schema applied.");
}

static async Task EnsureDataProtectionSchemaAsync(string connStr, Microsoft.Extensions.Logging.ILogger logger)
{
    if (string.IsNullOrWhiteSpace(connStr))
    {
        return;
    }

    await using var conn = new Npgsql.NpgsqlConnection(connStr);
    await conn.OpenAsync();

    await using (var cmd = new Npgsql.NpgsqlCommand("SELECT 1 FROM information_schema.tables WHERE table_schema = 'public' AND table_name = 'DataProtectionKeys'", conn))
    {
        var exists = await cmd.ExecuteScalarAsync();
        if (exists is not null)
        {
            return;
        }
    }

    const string sql = @"CREATE TABLE IF NOT EXISTS ""DataProtectionKeys"" (
""Id"" integer GENERATED BY DEFAULT AS IDENTITY PRIMARY KEY,
""FriendlyName"" text NULL,
""Xml"" text NULL
);";

    await using var create = new Npgsql.NpgsqlCommand(sql, conn);
    await create.ExecuteNonQueryAsync();

    logger.LogInformation("Created DataProtectionKeys table.");
}

static async Task EnsurePostgresDatabaseExistsAsync(string connStr, Microsoft.Extensions.Logging.ILogger logger)
{
    var csb = new NpgsqlConnectionStringBuilder(connStr);
    var targetDb = csb.Database;

    if (string.IsNullOrWhiteSpace(targetDb))
    {
        throw new InvalidOperationException("Connection string must specify a Database.");
    }

    // Connect to a known database to check/create the target.
    csb.Database = "postgres";

    await using var conn = new NpgsqlConnection(csb.ConnectionString);
    await conn.OpenAsync();

    await using var existsCmd = new NpgsqlCommand("SELECT 1 FROM pg_database WHERE datname = @db", conn);
    existsCmd.Parameters.AddWithValue("db", targetDb);
    var exists = await existsCmd.ExecuteScalarAsync();
    if (exists is not null)
    {
        return;
    }

    var quotedDb = targetDb.Replace("\"", "\"\"");
    await using var createCmd = new NpgsqlCommand($"CREATE DATABASE \"{quotedDb}\"", conn);
    await createCmd.ExecuteNonQueryAsync();

    logger.LogInformation("Created PostgreSQL database '{Database}'.", targetDb);
}

public partial class Program { }
