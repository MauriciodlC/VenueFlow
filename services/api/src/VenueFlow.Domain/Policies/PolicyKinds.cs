namespace VenueFlow.Domain.Policies;

/// <summary>
/// The fixed list of policy documents a venue can publish, one current version
/// each. Codes are stable API values; the web app owns the display labels.
/// </summary>
public static class PolicyKinds
{
    public const string HouseRules = "house_rules";
    public const string Cancellation = "cancellation";
    public const string Accessibility = "accessibility";
    public const string ArrivalAndParking = "arrival_and_parking";
    public const string FoodAndDrink = "food_and_drink";
    public const string Safety = "safety";

    public const int MaxLength = 32;

    public static IReadOnlyList<string> All { get; } =
        [HouseRules, Cancellation, Accessibility, ArrivalAndParking, FoodAndDrink, Safety];

    public static bool IsKnown(string? kind) => kind is not null && All.Contains(kind, StringComparer.Ordinal);

    public static string Require(string? kind) =>
        IsKnown(kind)
            ? kind!
            : throw new DomainException("policy_kind_invalid", $"kind must be one of: {string.Join(", ", All)}.");
}
