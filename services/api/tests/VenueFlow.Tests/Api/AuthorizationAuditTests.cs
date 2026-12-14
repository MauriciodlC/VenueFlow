using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using VenueFlow.Api.Pricing;
using VenueFlow.Domain.Accounts;
using VenueFlow.Infrastructure.Accounts;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Api;

/// <summary>One mapped route and who may call it, as declared by its authorization metadata.</summary>
internal sealed record RouteAccess(string Method, string Route, string Access);

/// <summary>Reads the access every mapped endpoint declares.</summary>
internal static partial class RouteInventory
{
    public const string Public = "public";
    public const string SignedIn = "signed-in";
    public const string Undeclared = "undeclared";

    public static IReadOnlyList<RouteAccess> Read(IServiceProvider services) =>
        services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(endpoint =>
            {
                var methods = endpoint.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? new[] { "ANY" };
                var route = Normalize(endpoint.RoutePattern.RawText ?? string.Empty);
                var access = AccessOf(endpoint);
                return methods.Select(method => new RouteAccess(method, route, access));
            })
            .OrderBy(item => item.Route, StringComparer.Ordinal)
            .ThenBy(item => item.Method, StringComparer.Ordinal)
            .ToList();

    /// <summary>Route constraints dropped, no trailing slash: <c>/api/holds/{holdId}</c>.</summary>
    public static string Normalize(string raw)
    {
        var route = Constraint().Replace(raw, "}");
        route = route.Length > 1 ? route.TrimEnd('/') : route;
        return route.StartsWith('/') ? route : "/" + route;
    }

    private static string AccessOf(Endpoint endpoint)
    {
        if (endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null)
        {
            return Public;
        }

        var authorize = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
        if (authorize.Count == 0)
        {
            return Undeclared;
        }

        var policies = authorize.Select(data => data.Policy).OfType<string>().Distinct().ToList();
        return policies.Count switch
        {
            0 when authorize.All(data => data.Roles is null) => SignedIn,
            1 when authorize.All(data => data.Roles is null) => policies[0],
            _ => string.Join('+', policies.Concat(authorize.Select(data => data.Roles).OfType<string>())),
        };
    }

    [GeneratedRegex(@":[^}]+}")]
    private static partial Regex Constraint();
}

/// <summary>
/// The authorization audit: every mapped route declares who may call it, the
/// declarations equal <c>docs/security/authorization-matrix.md</c>, and each
/// route answers every caller (signed out, guest, host, staff, admin) the way
/// its declaration says. Resource-bound checks (a guest's bookings, a host's
/// venues) are probed with a second account of the same role.
/// </summary>
public sealed class AuthorizationAuditTests(BookingApiFactory factory) : IClassFixture<BookingApiFactory>
{
    private static readonly string[] Roles = ["guest", "host", "staff", "admin"];

    [Fact]
    public void Every_route_declares_its_access_and_none_relies_on_the_fallback()
    {
        using var client = factory.CreateClient();
        var routes = RouteInventory.Read(factory.Services);

        Assert.NotEmpty(routes);
        Assert.DoesNotContain(routes, route => route.Access == RouteInventory.Undeclared);
        Assert.All(routes, route => Assert.Contains(route.Access, new[] { RouteInventory.Public, RouteInventory.SignedIn, "guest", "host", "admin" }));
    }

    [Fact]
    public void The_authorization_matrix_document_lists_exactly_the_mapped_routes()
    {
        using var client = factory.CreateClient();
        var mapped = RouteInventory.Read(factory.Services)
            .Select(route => $"{route.Method} {route.Route} {route.Access}")
            .ToList();

        var documented = AuthorizationMatrixDoc.Rows()
            .Select(row => $"{row.Method} {row.Route} {row.Access}")
            .OrderBy(row => row, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(mapped.Order(StringComparer.Ordinal), documented);
    }

    [Fact]
    public async Task Every_route_answers_each_caller_as_its_declaration_says()
    {
        var clients = new Dictionary<string, HttpClient> { ["anonymous"] = factory.CreateClient() };
        foreach (var role in Roles)
        {
            clients[role] = await factory.SignedInClientAsync($"{role}@example.test");
        }

        var failures = new List<string>();
        // Sign-out ends the probing clients' sessions, so it is called last.
        var routes = RouteInventory.Read(factory.Services)
            .Where(route => route.Method != "ANY")
            .OrderBy(route => route.Route == "/api/auth/logout")
            .ToList();
        foreach (var route in routes)
        {
            foreach (var (caller, client) in clients)
            {
                using var response = await client.SendAsync(Probe(route));
                var code = await CodeAsync(response);
                var allowed = route.Access switch
                {
                    RouteInventory.Public => true,
                    RouteInventory.SignedIn => caller != "anonymous",
                    _ => caller == route.Access,
                };

                // A refusal by the authorization middleware has no problem code;
                // a 401/403 from the endpoint itself always carries one.
                var middlewareRefusal = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden && code is null;
                var expected = allowed ? null : (HttpStatusCode?)(caller == "anonymous" ? HttpStatusCode.Unauthorized : HttpStatusCode.Forbidden);
                if (allowed ? middlewareRefusal : !(middlewareRefusal && response.StatusCode == expected))
                {
                    failures.Add($"{route.Method} {route.Route} as {caller}: {(int)response.StatusCode} {code}");
                }
            }
        }

        foreach (var client in clients.Values)
        {
            client.Dispose();
        }

        Assert.True(failures.Count == 0, string.Join("\n", failures));
    }

    [Fact]
    public async Task Unknown_paths_need_a_session_before_they_answer_not_found()
    {
        using var anonymous = factory.CreateClient();
        using var guest = await factory.SignedInClientAsync("guest@example.test");

        using var signedOut = await anonymous.GetAsync("/api/admin/users");
        using var signedIn = await guest.GetAsync("/api/admin/users");

        Assert.Equal(HttpStatusCode.Unauthorized, signedOut.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, signedIn.StatusCode);
    }

    [Fact]
    public async Task A_session_ends_when_its_account_is_removed()
    {
        var id = Guid.NewGuid();
        var email = await AddAccountAsync(id, "Removed Guest", UserRole.Guest);
        using var client = await factory.SignedInClientAsync(email);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/bookings")).StatusCode);

        await WithDbAsync(async db =>
        {
            db.Users.Remove(await db.Users.SingleAsync(user => user.Id == id));
            await db.SaveChangesAsync();
        });

        using var after = await client.GetAsync("/api/bookings");
        using var me = await client.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.Unauthorized, after.StatusCode);
        Assert.Contains(after.Headers.GetValues("Set-Cookie"), cookie => cookie.StartsWith("venueflow.session=;", StringComparison.Ordinal));
        Assert.Equal(HttpStatusCode.Unauthorized, me.StatusCode);
    }

    [Fact]
    public async Task A_session_issued_for_one_role_grants_nothing_after_the_role_changes()
    {
        var id = Guid.NewGuid();
        var email = await AddAccountAsync(id, "Changed Role", UserRole.Guest);
        using var client = await factory.SignedInClientAsync(email);

        // Same account id and e-mail, now a host: the old guest cookie is not
        // honoured as either role; signing in again issues a host session.
        await WithDbAsync(async db =>
        {
            db.Users.Remove(await db.Users.SingleAsync(user => user.Id == id));
            await db.SaveChangesAsync();
            var host = UserAccount.Create(id, email, "Changed Role", UserRole.Host);
            db.Scope.GetRequiredService<AccountPasswords>().Set(host, SeededApiFactory.DemoPassword);
            db.Context.Users.Add(host);
            await db.SaveChangesAsync();
        });

        using var asGuest = await client.GetAsync("/api/bookings");
        using var asHost = await client.GetAsync("/api/host/venues");
        Assert.Equal((HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized), (asGuest.StatusCode, asHost.StatusCode));

        using var again = await factory.SignedInClientAsync(email);
        Assert.Equal(HttpStatusCode.OK, (await again.GetAsync("/api/host/venues")).StatusCode);
    }

    [Fact]
    public async Task Resource_bound_routes_hide_another_accounts_records()
    {
        using var guest = await factory.SignedInClientAsync("guest@example.test");
        using var second = await factory.SignedInClientAsync(BookingApiFactory.SecondGuestEmail);
        using var otherHost = await factory.SignedInClientAsync("other-host@example.test");

        var (_, start) = CancellationSteps.Slot(DayOfWeek.Thursday, 15, 0, minDaysAhead: 10);
        using var quoted = await guest.PostAsJsonAsync("/api/quotes", new { venueId = CancellationSteps.Riverside, roomId = CancellationSteps.QuietRoom, startUtc = start, partySize = 1 });
        var quote = (await quoted.Content.ReadFromJsonAsync<QuoteResponse>())!;
        var booking = await CancellationSteps.BookAsync(guest, start.AddHours(1), 2, "audit-owner");

        var guestReads = new[]
        {
            $"/api/quotes/{quote.Id}",
            $"/api/holds/{booking.HoldId}",
            $"/api/bookings/{booking.Id}",
            $"/api/bookings/{booking.Id}/cancellation-preview",
            $"/api/bookings/{booking.Id}/cancellation",
            $"/api/bookings/{booking.Id}/history",
        };
        foreach (var path in guestReads)
        {
            using var mine = await guest.GetAsync(path);
            using var theirs = await second.GetAsync(path);
            Assert.True(mine.StatusCode != HttpStatusCode.NotFound || path.EndsWith("/cancellation", StringComparison.Ordinal), path);
            Assert.Equal((path, HttpStatusCode.NotFound), (path, theirs.StatusCode));
        }

        using var cancel = await second.PostAsJsonAsync($"/api/bookings/{booking.Id}/cancel", new { });
        using var confirmAgain = await second.PostAsJsonAsync("/api/bookings/confirm", new { holdId = booking.HoldId });
        var secondList = await second.GetFromJsonAsync<JsonElement>("/api/bookings?when=upcoming");
        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
        Assert.Contains(confirmAgain.StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.BadRequest });
        Assert.DoesNotContain(booking.Id.ToString(), secondList.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Equal("confirmed", (await guest.GetFromJsonAsync<JsonElement>($"/api/bookings/{booking.Id}")).GetProperty("status").GetString());

        var hostPaths = new[]
        {
            (HttpMethod.Get, $"/api/host/venues/{CancellationSteps.Riverside}"),
            (HttpMethod.Get, $"/api/host/venues/{CancellationSteps.Riverside}/bookings"),
            (HttpMethod.Get, $"/api/host/venues/{CancellationSteps.Riverside}/pricing"),
            (HttpMethod.Get, $"/api/host/venues/{CancellationSteps.Riverside}/rooms"),
            (HttpMethod.Get, $"/api/host/venues/{CancellationSteps.Riverside}/policies"),
            (HttpMethod.Post, $"/api/host/bookings/{booking.Id}/check-in"),
        };
        foreach (var (method, path) in hostPaths)
        {
            using var response = await otherHost.SendAsync(new HttpRequestMessage(method, path));
            Assert.Equal((path, HttpStatusCode.NotFound), (path, response.StatusCode));
        }
    }

    private static HttpRequestMessage Probe(RouteAccess route)
    {
        var path = Regex.Replace(route.Route, "{(?<name>[^}]+)}", match => match.Groups["name"].Value switch
        {
            "kind" => "house_rules",
            "version" => "1",
            _ => Guid.NewGuid().ToString(),
        });
        var request = new HttpRequestMessage(new HttpMethod(route.Method), path);
        if (route.Method is "POST" or "PUT")
        {
            request.Content = JsonContent.Create(new { });
        }

        return request;
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        var text = await response.Content.ReadAsStringAsync();
        try
        {
            using var body = JsonDocument.Parse(text);
            return body.RootElement.ValueKind == JsonValueKind.Object && body.RootElement.TryGetProperty("code", out var code)
                ? code.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private async Task<string> AddAccountAsync(Guid id, string name, UserRole role)
    {
        var email = $"audit-{id:N}@example.test";
        await WithDbAsync(async db =>
        {
            var account = UserAccount.Create(id, email, name, role);
            db.Scope.GetRequiredService<AccountPasswords>().Set(account, SeededApiFactory.DemoPassword);
            db.Context.Users.Add(account);
            await db.SaveChangesAsync();
        });
        return email;
    }

    private async Task WithDbAsync(Func<DbScope, Task> action)
    {
        using var scope = factory.Services.CreateScope();
        await action(new DbScope(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>()));
    }

    private sealed record DbScope(IServiceProvider Scope, VenueFlowDbContext Context)
    {
        public DbSet<UserAccount> Users => Context.Users;

        public Task<int> SaveChangesAsync() => Context.SaveChangesAsync();
    }
}

/// <summary>Reads the route table of <c>docs/security/authorization-matrix.md</c>.</summary>
internal static class AuthorizationMatrixDoc
{
    public static IReadOnlyList<RouteAccess> Rows()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "security", "authorization-matrix.md"));
        var start = text.IndexOf("<!-- routes:start -->", StringComparison.Ordinal);
        var end = text.IndexOf("<!-- routes:end -->", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "routes markers missing");

        return text[start..end]
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith('|') && !line.StartsWith("| Method", StringComparison.Ordinal) && !line.StartsWith("|--", StringComparison.Ordinal) && !line.StartsWith("| ---", StringComparison.Ordinal))
            .Select(line => line.Trim('|').Split('|').Select(cell => cell.Trim().Trim('`')).ToArray())
            .Select(cells => new RouteAccess(cells[0], cells[1], cells[2]))
            .ToList();
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !Directory.Exists(Path.Combine(directory.FullName, "docs", "security")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new DirectoryNotFoundException("Could not find the repository's docs/security folder.");
    }
}
