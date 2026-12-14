using Microsoft.AspNetCore.Authorization;
using VenueFlow.Domain.Accounts;

namespace VenueFlow.Api.Auth;

internal static class AuthPolicies
{
    /// <summary>Signed-in host accounts. Ownership of a specific venue is checked per request.</summary>
    public const string Host = "host";

    /// <summary>Signed-in guest accounts: the only role that requests quotes and books.</summary>
    public const string Guest = "guest";

    /// <summary>Signed-in admin accounts: operations monitoring.</summary>
    public const string Admin = "admin";

    /// <summary>
    /// Deny by default: an endpoint (or unknown path) without its own
    /// authorization metadata needs a signed-in user. Public routes opt out
    /// with <c>AllowAnonymous()</c>; docs/security/authorization-matrix.md lists them.
    /// </summary>
    public static void Add(AuthorizationOptions options)
    {
        options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
        options.AddPolicy(Host, policy => policy.RequireAuthenticatedUser().RequireRole(nameof(UserRole.Host)));
        options.AddPolicy(Guest, policy => policy.RequireAuthenticatedUser().RequireRole(nameof(UserRole.Guest)));
        options.AddPolicy(Admin, policy => policy.RequireAuthenticatedUser().RequireRole(nameof(UserRole.Admin)));
    }
}
