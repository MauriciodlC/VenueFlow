using VenueFlow.Infrastructure.Operations;

namespace VenueFlow.Api.Operations;

/// <summary>
/// Runs an <see cref="OperationsPass"/> every <see cref="OperationsOptions.IntervalSeconds"/>.
/// A failing pass (database down, for example) is logged with its exception type and
/// retried on the next tick; it never stops the API.
/// </summary>
public sealed partial class OperationsWorker(
    OperationsPass pass,
    OperationsOptions options,
    ILogger<OperationsWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(options.IntervalSeconds));
        do
        {
            try
            {
                var result = await pass.RunAsync(stoppingToken);
                if (result.HoldsExpired + result.WaitlistOffersMade + result.OutboxDispatched + result.OutboxRetrying + result.OutboxFailed > 0)
                {
                    PassFinished(logger, result.HoldsExpired, result.WaitlistOffersMade, result.OutboxDispatched, result.OutboxRetrying, result.OutboxFailed);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception error)
            {
                PassFailed(logger, error.GetType().FullName ?? "unknown");
            }
        }
        while (await WaitAsync(timer, stoppingToken));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Operations pass: {HoldsExpired} hold(s) expired, {OffersMade} waitlist offer(s) made, {Dispatched} outbox event(s) published, {Retrying} to retry, {Failed} parked.")]
    private static partial void PassFinished(ILogger logger, int holdsExpired, int offersMade, int dispatched, int retrying, int failed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Operations pass failed with {ExceptionType}; retrying on the next tick.")]
    private static partial void PassFailed(ILogger logger, string exceptionType);
}
