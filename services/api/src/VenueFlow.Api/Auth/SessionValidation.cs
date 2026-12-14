using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Api.Auth;

/// <summary>
/// Re-checks a session cookie against the accounts table on every request.
/// Without it a cookie issued before an account was removed or given another
/// role kept its old permissions until it expired (8 hours, sliding). Costs one
/// indexed primary-key read per signed-in request.
/// </summary>
internal static class SessionValidation
{
    public static async Task ValidateAsync(CookieValidatePrincipalContext context)
    {
        var userId = context.Principal?.UserId();
        var role = context.Principal?.FindFirstValue(ClaimTypes.Role);
        if (userId is { } id && role is not null)
        {
            var db = context.HttpContext.RequestServices.GetRequiredService<VenueFlowDbContext>();
            var current = await db.Users
                .AsNoTracking()
                .Where(user => user.Id == id)
                .Select(user => (Domain.Accounts.UserRole?)user.Role)
                .SingleOrDefaultAsync(context.HttpContext.RequestAborted);
            if (current is { } stored && string.Equals(stored.ToString(), role, StringComparison.Ordinal))
            {
                return;
            }
        }

        context.RejectPrincipal();
        await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    }
}
