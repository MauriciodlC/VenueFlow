using System.Reflection;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using VenueFlow.Api.Auth;
using VenueFlow.Api.Bookings;
using VenueFlow.Api.Deployment;
using VenueFlow.Api.Discovery;
using VenueFlow.Api.Health;
using VenueFlow.Api.Inventory;
using VenueFlow.Api.Operations;
using VenueFlow.Api.Policies;
using VenueFlow.Api.Pricing;
using VenueFlow.Api.Search;
using VenueFlow.Api.Venues;
using VenueFlow.Infrastructure;
using VenueFlow.Infrastructure.Accounts;
using VenueFlow.Infrastructure.Operations;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Policies;
using VenueFlow.Infrastructure.Search;
using VenueFlow.Infrastructure.Seeding;

// `dotnet VenueFlow.Api.dll worker` runs only the operations timer (hold-expiry
// sweep + outbox relay), without an HTTP server: the staging background worker.
if (args.Contains("worker", StringComparer.Ordinal))
{
    await WorkerHost.RunAsync(args);
    return;
}

var builder = WebApplication.CreateBuilder(args);

// DATABASE_URL / REDIS_URL (hosting platform) win over ConnectionStrings:*.
var postgres = DeploymentSettings.Postgres(builder.Configuration);
var redis = DeploymentSettings.Redis(builder.Configuration);
DeploymentSettings.ThrowIfUnsafe(builder.Environment, builder.Configuration, postgres);
var trustedProxyHops = DeploymentSettings.TrustedProxyHops(builder.Configuration);

builder.Services.AddVenueFlowPersistence(postgres);
builder.Services.AddOpenApi();
builder.Services.AddProblemDetails();
// A body that can't be read as the endpoint's request type is a plain 400
// problem in every environment: no exception, stack trace or parser message
// (which can quote the caller's input) in the response, Development included.
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = false);
builder.Services.AddSingleton(TimeProvider.System);

// Session cookie for the Vue app (same origin through the Vite proxy). API
// callers get 401/403 instead of the default redirects to a login page.
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.Name = "venueflow.session";
        options.Cookie.HttpOnly = true;
        options.Cookie.SameSite = SameSiteMode.Strict;
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
        // The cookie carries the role it was issued with; every request checks
        // the account still exists with that role (else the session ends).
        options.Events.OnValidatePrincipal = SessionValidation.ValidateAsync;
        options.Events.OnRedirectToLogin = context =>
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return Task.CompletedTask;
        };
        options.Events.OnRedirectToAccessDenied = context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
    });
builder.Services.AddAuthorization(AuthPolicies.Add);

// Natural-language search suggestions (section Ai, provider mock by default).
// Separate from booking: when the model is off or failing, only the suggestion stops.
var searchIntent = builder.Configuration.GetSection("Ai").Get<SearchIntentOptions>() ?? new SearchIntentOptions();
builder.Services.AddSearchIntent(searchIntent);
builder.Services.AddSearchIntentRateLimit(searchIntent);

// Venue policy versions, retrieval and the cited policy assistant (same Ai provider).
builder.Services.AddPolicyAssistant(searchIntent);

// Background work (section Operations): hold-expiry sweep and outbox relay.
// IntervalSeconds 0 turns the timer off; `dotnet run -- ops-once` runs one pass.
var operations = builder.Configuration.GetSection("Operations").Get<OperationsOptions>() ?? new OperationsOptions();
// Alert thresholds for GET /api/admin/operations/status (section Monitoring).
var monitoring = builder.Configuration.GetSection("Monitoring").Get<MonitoringOptions>() ?? new MonitoringOptions();
monitoring.Validate();
builder.Services.AddSingleton(monitoring);
builder.Services.AddOperations(operations);
if (operations.IntervalSeconds > 0 && !args.Any(arg => arg is "seed" or "ops-once" or "migrate"))
{
    builder.Services.AddHostedService<OperationsWorker>();
}

// Readiness covers the database (source of truth) and Redis (advisory cache).
builder.Services.AddHealthChecks()
    .AddDbContextCheck<VenueFlowDbContext>(name: "database", tags: [HealthTags.Ready])
    .AddRedis(redis, name: "redis", tags: [HealthTags.Ready], timeout: TimeSpan.FromSeconds(3));

// Behind the platform edge and the web server's /api/ proxy TLS has already ended:
// trust X-Forwarded-Proto/-For from exactly that many hops (the address that many
// entries from the right is the client, so a forged header can't pick the rate-limit key).
if (trustedProxyHops > 0)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = trustedProxyHops;
        // The API is only reachable on the platform's private network.
        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
    });
    builder.Services.AddHsts(options => options.MaxAge = TimeSpan.FromDays(1));
    builder.Services.AddHttpsRedirection(options => options.HttpsPort = 443);
}

var app = builder.Build();

// `dotnet VenueFlow.Api.dll migrate` applies pending migrations and exits: the
// staging pre-deploy step, so a failed migration stops the release before new
// code serves traffic. Seeds nothing.
if (args.Contains("migrate", StringComparer.Ordinal))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
    await db.Database.MigrateAsync();
    app.Logger.LogInformation("Database schema is up to date.");
    return;
}

// `dotnet run -- seed` applies pending migrations, inserts the demo accounts and
// venues (plus the 30-venue discovery catalog with `--catalog`) and exits
// without serving requests. Safe to run repeatedly. New demo
// accounts get the password from Demo:Password (DEMO_PASSWORD in the local .env).
if (args.Contains("seed", StringComparer.Ordinal))
{
    await using var scope = app.Services.CreateAsyncScope();
    var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
    await db.Database.MigrateAsync();
    var passwords = scope.ServiceProvider.GetRequiredService<AccountPasswords>();
    var seeded = await DemoSeeder.SeedAsync(db, passwords, app.Configuration["Demo:Password"]);
    app.Logger.LogInformation(
        "Demo seed finished: {AccountsAdded} account(s) and {VenuesAdded} venue(s) added; {AccountsPresent} account(s) and {VenuesPresent} venue(s) already present.",
        seeded.AccountsAdded,
        seeded.VenuesAdded,
        seeded.AccountsAlreadyPresent,
        seeded.VenuesAlreadyPresent);
    if (args.Contains("--catalog", StringComparer.Ordinal))
    {
        var catalogAdded = await DemoCatalog.SeedAsync(db, passwords, app.Configuration["Demo:Password"]);
        app.Logger.LogInformation(
            "Catalog seed finished: {CatalogAdded} of {CatalogCount} catalog venue(s) added.",
            catalogAdded,
            DemoCatalog.VenueCount);
    }

    return;
}

// `dotnet run -- ops-once` runs one operations pass (expire holds, relay the
// outbox) against the configured database and exits. Exit code 1 when an
// event was parked as failed in this pass.
if (args.Contains("ops-once", StringComparer.Ordinal))
{
    var pass = await app.Services.GetRequiredService<OperationsPass>().RunAsync(CancellationToken.None);
    app.Logger.LogInformation(
        "Operations pass finished: {HoldsExpired} hold(s) expired, {OffersMade} waitlist offer(s) made, {Dispatched} outbox event(s) published, {Retrying} to retry, {Failed} parked.",
        pass.HoldsExpired,
        pass.WaitlistOffersMade,
        pass.OutboxDispatched,
        pass.OutboxRetrying,
        pass.OutboxFailed);
    Environment.ExitCode = pass.OutboxFailed > 0 ? 1 : 0;
    return;
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
}

if (trustedProxyHops > 0)
{
    app.UseForwardedHeaders();
    // Health probes come from inside the platform over plain HTTP; everything
    // else must have arrived over HTTPS at the edge.
    app.UseWhen(
        context => !context.Request.Path.StartsWithSegments("/health", StringComparison.Ordinal),
        branch =>
        {
            branch.UseHsts();
            branch.UseHttpsRedirection();
        });
}

// Every answer is JSON (or empty); browsers must not sniff it into HTML.
app.Use((context, next) =>
{
    context.Response.Headers.XContentTypeOptions = "nosniff";
    return next(context);
});
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();

// Liveness runs no checks: it only proves the process is serving requests.
app.MapHealthChecks("/health/live", new HealthCheckOptions
{
    Predicate = _ => false,
    ResponseWriter = HealthResponse.WriteAsync,
}).AllowAnonymous();

app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains(HealthTags.Ready),
    ResponseWriter = HealthResponse.WriteAsync,
}).AllowAnonymous();

app.MapGet("/api/info", () => new ServiceInfo("venueflow-api", ServiceInfo.CurrentVersion, ServiceInfo.CurrentApiContract))
    .WithName("GetServiceInfo")
    .WithSummary("Service name and version")
    .AllowAnonymous()
    .Produces<ServiceInfo>();

app.MapAuthEndpoints();
app.MapHostVenueEndpoints();
app.MapRoomScheduleEndpoints();
app.MapHostPricingEndpoints();
app.MapDiscoveryEndpoints();
app.MapSearchIntentEndpoints();
app.MapPolicyEndpoints();
app.MapQuoteEndpoints();
app.MapBookingEndpoints();
app.MapWaitlistEndpoints();
app.MapHostBookingEndpoints();
app.MapOperationsStatusEndpoints();

await app.RunAsync();

/// <summary>
/// Basic service metadata used by the web client and smoke checks.
/// <c>Version</c> is the release (semantic version, pre-release suffix kept);
/// <c>ApiContract</c> names the frozen HTTP contract the build serves
/// (<c>docs/release/openapi-v1.json</c>).
/// </summary>
public sealed record ServiceInfo(string Name, string Version, string ApiContract)
{
    public const string CurrentApiContract = "v1";

    public static string CurrentVersion { get; } = ReadVersion();

    private static string ReadVersion()
    {
        var informational = typeof(ServiceInfo).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(informational))
        {
            return typeof(ServiceInfo).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        }

        // Build metadata ("+<commit>") is not part of the release version.
        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? informational : informational[..plus];
    }
}

public partial class Program;
