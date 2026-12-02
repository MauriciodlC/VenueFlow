using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using VenueFlow.Domain.Accounts;
using VenueFlow.Infrastructure.Accounts;
using VenueFlow.Infrastructure.Persistence;

namespace VenueFlow.Tests.Api;

/// <summary>A clock tests can move forward, starting at the real current time.</summary>
public sealed class MutableClock : TimeProvider
{
    private DateTimeOffset _now = DateTimeOffset.UtcNow;

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan by) => _now += by;
}

/// <summary>
/// The demo seed with a second guest account and a clock the tests control,
/// so hold expiry can be exercised without waiting.
/// </summary>
public sealed class BookingApiFactory : SeededApiFactory
{
    public const string SecondGuestEmail = "second-guest@example.test";

    public static readonly Guid SecondGuestId = Guid.Parse("5e0a1d7c-3b2f-4a8e-9c61-0d4f7b2a9b01");

    public MutableClock Clock { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(Clock);
        });
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        var passwords = scope.ServiceProvider.GetRequiredService<AccountPasswords>();
        var second = UserAccount.Create(SecondGuestId, SecondGuestEmail, "Sam Second", UserRole.Guest);
        passwords.Set(second, DemoPassword);
        db.Users.Add(second);
        db.SaveChanges();

        return host;
    }
}
