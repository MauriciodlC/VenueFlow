using VenueFlow.Domain;

namespace VenueFlow.Api.Http;

/// <summary>
/// Problem Details responses with a stable <c>code</c> extension the web client
/// can switch on (it never has to parse the human-readable detail).
/// </summary>
internal static class ApiProblems
{
    // Rule violations caused by the listing's current state rather than by the input.
    private static readonly HashSet<string> ConflictCodes = new(StringComparer.Ordinal)
    {
        "venue_not_editable",
        "venue_status_transition_invalid",
        "currency_mismatch",
        "inventory_unavailable",
        "quote_expired",
        "hold_expired",
        "hold_already_confirmed",
        "idempotency_key_reused",
        "booking_already_started",
        "booking_already_cancelled",
        "booking_not_cancellable",
        "cancellation_terms_changed",
        "booking_already_checked_in",
        "booking_not_checkable",
        "check_in_not_open",
        "check_in_closed",
        "stale_version",
        "seats_available",
        "waitlist_already_joined",
        "hold_is_waitlist_offer",
        "waitlist_offer_expired",
        "waitlist_offer_accepted",
        "waitlist_offer_declined",
    };

    // Problems with the request's headers rather than its body.
    private static readonly HashSet<string> BadRequestCodes = new(StringComparer.Ordinal)
    {
        "idempotency_key_required",
        "idempotency_key_invalid",
    };

    // The guest's own resources by id; someone else's looks the same as a missing one.
    // (Domain rules such as a body naming a foreign room keep 422 room_not_found.)
    private static readonly HashSet<string> NotFoundCodes = new(StringComparer.Ordinal)
    {
        "quote_not_found",
        "hold_not_found",
        "booking_not_found",
        "waitlist_entry_not_found",
        "waitlist_offer_not_found",
    };

    public static IResult Problem(int status, string code, string detail) =>
        Results.Problem(
            statusCode: status,
            detail: detail,
            extensions: new Dictionary<string, object?> { ["code"] = code });

    /// <summary>
    /// 409 for state conflicts, 400 for bad headers, 404 for a guest's resource
    /// that is missing or not theirs, else 422.
    /// </summary>
    public static IResult FromDomain(DomainException error) =>
        Problem(
            error.Code switch
            {
                _ when ConflictCodes.Contains(error.Code) => StatusCodes.Status409Conflict,
                _ when BadRequestCodes.Contains(error.Code) => StatusCodes.Status400BadRequest,
                _ when NotFoundCodes.Contains(error.Code) => StatusCodes.Status404NotFound,
                _ => StatusCodes.Status422UnprocessableEntity,
            },
            error.Code,
            error.Message);

    public static IResult NotFound(string what) =>
        Problem(StatusCodes.Status404NotFound, $"{what}_not_found", $"No {what.Replace('_', ' ')} with that id.");
}
