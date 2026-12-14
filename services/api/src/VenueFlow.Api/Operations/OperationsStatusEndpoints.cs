using VenueFlow.Api.Auth;
using VenueFlow.Infrastructure.Operations;

namespace VenueFlow.Api.Operations;

/// <summary>One alert in <see cref="OperationsStatusResponse"/>.</summary>
public sealed record OperationsAlertResponse(string Code, int Count, string Message);

/// <summary>
/// The background work's state for an operator. <c>status</c> is <c>ok</c> or
/// <c>alert</c>; every alert has a stable <c>code</c>
/// (<c>stranded_holds</c>, <c>overdue_waitlist_offers</c>, <c>outbox_backlog</c>,
/// <c>outbox_parked</c>). Counts only: no ids, names or amounts.
/// </summary>
public sealed record OperationsStatusResponse(
    string Status,
    DateTimeOffset CheckedAtUtc,
    int ActiveHolds,
    int StrandedHolds,
    int PendingWaitlistOffers,
    int OverdueWaitlistOffers,
    int OutboxPending,
    int OutboxDue,
    int OutboxRetrying,
    int OutboxParked,
    int? OldestDueOutboxSeconds,
    IReadOnlyList<OperationsAlertResponse> Alerts);

/// <summary>
/// <c>GET /api/admin/operations/status</c>: what the hold sweep, the waitlist
/// sweep and the outbox relay have left undone. Admins only. It always answers
/// 200 while the database answers — the body's <c>status</c> carries the alert,
/// so a monitor can tell "the API is down" (no answer) from "the worker is stuck"
/// (<c>alert</c>). docs/ops/monitoring.md explains each alert.
/// </summary>
internal static class OperationsStatusEndpoints
{
    public static void MapOperationsStatusEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/admin/operations/status", GetAsync)
            .WithTags("Operations")
            .WithName("GetOperationsStatus")
            .WithSummary("Background work state and alerts (admins only)")
            .RequireAuthorization(AuthPolicies.Admin)
            .Produces<OperationsStatusResponse>();
    }

    private static async Task<IResult> GetAsync(HttpContext http, OperationsMonitor monitor, CancellationToken cancellationToken)
    {
        var snapshot = await monitor.CheckAsync(cancellationToken);
        http.Response.Headers.CacheControl = "no-store";
        return Results.Ok(new OperationsStatusResponse(
            snapshot.Status,
            snapshot.CheckedAtUtc,
            snapshot.ActiveHolds,
            snapshot.StrandedHolds,
            snapshot.PendingWaitlistOffers,
            snapshot.OverdueWaitlistOffers,
            snapshot.OutboxPending,
            snapshot.OutboxDue,
            snapshot.OutboxRetrying,
            snapshot.OutboxParked,
            snapshot.OldestDueOutboxSeconds,
            snapshot.Alerts.Select(alert => new OperationsAlertResponse(alert.Code, alert.Count, alert.Message)).ToList()));
    }
}
