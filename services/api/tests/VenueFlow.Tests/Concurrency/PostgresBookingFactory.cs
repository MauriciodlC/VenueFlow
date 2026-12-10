using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Npgsql;
using VenueFlow.Domain.Accounts;
using VenueFlow.Infrastructure.Accounts;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Seeding;
using VenueFlow.Tests.Api;

namespace VenueFlow.Tests.Concurrency;

/// <summary>
/// Marks a test that needs a real PostgreSQL server. It runs only when
/// <c>VENUEFLOW_TEST_POSTGRES</c> holds a connection string for a role that
/// may create databases; otherwise it is reported as skipped.
/// </summary>
public sealed class PostgresFactAttribute : FactAttribute
{
    public const string Variable = "VENUEFLOW_TEST_POSTGRES";

    public PostgresFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(Variable)))
        {
            Skip = $"Set {Variable} to run the PostgreSQL concurrency tests.";
        }
    }
}

/// <summary>
/// The real API on a throwaway PostgreSQL database: migrated from scratch,
/// demo seed plus <see cref="GuestCount"/> extra guest accounts. Unlike the
/// in-memory factories, row locks, unique indexes and check constraints all
/// apply here. The database is dropped when the fixture is disposed.
/// </summary>
public sealed class PostgresBookingFactory : WebApplicationFactory<Program>
{
    public const int GuestCount = 50;

    private readonly string? _adminConnection = Environment.GetEnvironmentVariable(PostgresFactAttribute.Variable);
    private readonly string _databaseName = $"venueflow_it_{Guid.NewGuid():N}";
    private string? _connectionString;

    public static string GuestEmail(int index) => $"load-guest-{index:D2}@example.test";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Development");
        builder.UseSetting("ConnectionStrings:Postgres", ConnectionString());
        builder.UseSetting("ConnectionStrings:Redis", "127.0.0.1:1,abortConnect=false,connectTimeout=200");
        builder.UseSetting("Operations:IntervalSeconds", "0"); // tests run passes themselves
    }

    protected override IHost CreateHost(IHostBuilder builder)
    {
        var host = base.CreateHost(builder);

        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
        var passwords = scope.ServiceProvider.GetRequiredService<AccountPasswords>();
        db.Database.Migrate();
        DemoSeeder.SeedAsync(db, passwords, SeededApiFactory.DemoPassword).GetAwaiter().GetResult();
        for (var index = 0; index < GuestCount; index++)
        {
            var guest = UserAccount.Create(Guid.NewGuid(), GuestEmail(index), $"Load Guest {index:D2}", UserRole.Guest);
            passwords.Set(guest, SeededApiFactory.DemoPassword);
            db.Users.Add(guest);
        }

        db.SaveChanges();
        return host;
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        if (_connectionString is null || _adminConnection is null)
        {
            return;
        }

        NpgsqlConnection.ClearAllPools();
        await using var admin = new NpgsqlConnection(_adminConnection);
        await admin.OpenAsync();
        await using var drop = new NpgsqlCommand($"DROP DATABASE IF EXISTS \"{_databaseName}\" WITH (FORCE)", admin);
        await drop.ExecuteNonQueryAsync();
    }

    private string ConnectionString()
    {
        if (_connectionString is not null)
        {
            return _connectionString;
        }

        if (string.IsNullOrWhiteSpace(_adminConnection))
        {
            throw new InvalidOperationException($"{PostgresFactAttribute.Variable} is not set.");
        }

        using (var admin = new NpgsqlConnection(_adminConnection))
        {
            admin.Open();
            using var create = new NpgsqlCommand($"CREATE DATABASE \"{_databaseName}\" ENCODING 'UTF8' TEMPLATE template0", admin);
            create.ExecuteNonQuery();
        }

        _connectionString = new NpgsqlConnectionStringBuilder(_adminConnection)
        {
            Database = _databaseName,
        }.ConnectionString;
        return _connectionString;
    }
}
