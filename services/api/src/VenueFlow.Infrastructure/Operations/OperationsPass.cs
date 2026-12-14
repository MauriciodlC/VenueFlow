using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace VenueFlow.Infrastructure.Operations;

/// <summary>What one operations pass did.</summary>
public sealed record OperationsPassResult(int HoldsExpired, int OutboxDispatched, int OutboxRetrying, int OutboxFailed, int WaitlistOffersMade = 0);

/// <summary>
/// One pass of the background work: sweep expired holds batch by batch until
/// none are left, settle the waitlists that have expired offers or free
/// seats, then relay due outbox events until a batch comes back short
/// or <see cref="OperationsOptions.MaxOutboxBatchesPerPass"/> is reached. Each
/// batch uses a fresh scope (its own <c>DbContext</c> and transaction).
/// </summary>
public sealed class OperationsPass(IServiceScopeFactory scopes, OperationsOptions options)
{
    // A safety stop for the sweep: holds are created far slower than a batch clears them.
    private const int MaxHoldBatchesPerPass = 50;

    /// <summary>Runs one pass and records it in <see cref="VenueFlowMetrics"/> (also when it throws).</summary>
    public async Task<OperationsPassResult> RunAsync(CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        try
        {
            var result = await RunPassAsync(cancellationToken);
            VenueFlowMetrics.RecordPass(result, Stopwatch.GetElapsedTime(started));
            return result;
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            VenueFlowMetrics.RecordFailedPass(Stopwatch.GetElapsedTime(started));
            throw;
        }
    }

    private async Task<OperationsPassResult> RunPassAsync(CancellationToken cancellationToken)
    {
        var expired = 0;
        for (var batch = 0; batch < MaxHoldBatchesPerPass; batch++)
        {
            await using var scope = scopes.CreateAsyncScope();
            var marked = await scope.ServiceProvider.GetRequiredService<HoldExpirySweeper>().SweepBatchAsync(cancellationToken);
            expired += marked;
            if (marked < options.HoldBatchSize)
            {
                break;
            }
        }

        int offersMade;
        await using (var scope = scopes.CreateAsyncScope())
        {
            offersMade = await scope.ServiceProvider.GetRequiredService<WaitlistSweeper>().SweepAsync(cancellationToken);
        }

        int dispatched = 0, retrying = 0, failed = 0;
        for (var batch = 0; batch < options.MaxOutboxBatchesPerPass; batch++)
        {
            await using var scope = scopes.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<OutboxRelay>().RelayBatchAsync(cancellationToken);
            dispatched += result.Dispatched;
            retrying += result.Retrying;
            failed += result.Failed;
            if (result.Claimed < options.OutboxBatchSize)
            {
                break;
            }
        }

        return new OperationsPassResult(expired, dispatched, retrying, failed, offersMade);
    }
}

public static class OperationsServiceCollectionExtensions
{
    /// <summary>Registers the sweeps, the relay and the default (logging) publisher.</summary>
    public static IServiceCollection AddOperations(this IServiceCollection services, OperationsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        services.AddSingleton(options);
        services.AddSingleton<IOutboxPublisher, LoggingOutboxPublisher>();
        services.AddScoped<HoldExpirySweeper>();
        services.AddScoped<WaitlistSweeper>();
        services.AddScoped<OutboxRelay>();
        services.AddSingleton<OperationsPass>();
        services.AddScoped<OperationsMonitor>();
        services.TryAddSingleton(new MonitoringOptions());
        return services;
    }
}
