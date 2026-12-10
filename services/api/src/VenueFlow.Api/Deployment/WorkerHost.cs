using VenueFlow.Api.Operations;
using VenueFlow.Infrastructure;
using VenueFlow.Infrastructure.Operations;

namespace VenueFlow.Api.Deployment;

/// <summary>
/// The <c>worker</c> command: a generic host (no HTTP server) that runs the
/// <see cref="OperationsWorker"/> timer until SIGTERM. It reads the same settings
/// and refuses the same unsafe settings as the API, so the staging worker can run
/// the API image with the API's environment. Running it next to API instances that
/// also have the timer on is safe (batches are claimed with <c>SKIP LOCKED</c>), but
/// staging turns the API's timer off so delivery happens in one place.
/// </summary>
public static class WorkerHost
{
    public static async Task RunAsync(string[] args)
    {
        // The generic host only reads DOTNET_ENVIRONMENT; the API image sets
        // ASPNETCORE_ENVIRONMENT, so honour it too (same environment, same checks).
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = args.Where(arg => arg != "worker").ToArray(),
            EnvironmentName = Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
                ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"),
        });
        var postgres = DeploymentSettings.Postgres(builder.Configuration);
        DeploymentSettings.ThrowIfUnsafe(builder.Environment, builder.Configuration, postgres);

        var operations = builder.Configuration.GetSection("Operations").Get<OperationsOptions>() ?? new OperationsOptions();
        if (operations.IntervalSeconds < 1)
        {
            throw new InvalidOperationException("The worker needs Operations:IntervalSeconds of 1 or more.");
        }

        builder.Services.AddVenueFlowPersistence(postgres);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddOperations(operations);
        builder.Services.AddHostedService<OperationsWorker>();
        // Give an in-flight batch time to commit before the platform kills the process.
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(25));

        using var host = builder.Build();
        host.Services.GetRequiredService<ILoggerFactory>()
            .CreateLogger("VenueFlow.Worker")
            .LogInformation("Operations worker started: a pass every {IntervalSeconds} s.", operations.IntervalSeconds);
        await host.RunAsync();
    }
}
