using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Npgsql;
using VenueFlow.Api.Deployment;

namespace VenueFlow.Tests.Deployment;

public sealed class DeploymentSettingsTests
{
    [Fact]
    public void Database_url_becomes_an_npgsql_connection_string_that_requires_tls_by_default()
    {
        var parsed = new NpgsqlConnectionStringBuilder(
            DeploymentSettings.PostgresFromUrl("postgresql://venue%40flow:p%3Ass%2Fw0rd@dpg-staging-a.internal:6543/venueflow_db"));

        Assert.Equal("dpg-staging-a.internal", parsed.Host);
        Assert.Equal(6543, parsed.Port);
        Assert.Equal("venueflow_db", parsed.Database);
        Assert.Equal("venue@flow", parsed.Username);
        Assert.Equal("p:ss/w0rd", parsed.Password);
        Assert.Equal(SslMode.Require, parsed.SslMode);
    }

    [Theory]
    [InlineData("postgres://u:p@db/app", null, 5432, SslMode.Require)]
    [InlineData("postgres://u:p@db/app?sslmode=verify-full", null, 5432, SslMode.VerifyFull)]
    [InlineData("postgres://u:p@db:5433/app?sslmode=verify-full", "disable", 5433, SslMode.Disable)]
    [InlineData("postgresql://u:p@db/app", "Verify-CA", 5432, SslMode.VerifyCA)]
    public void Ssl_mode_comes_from_the_setting_then_the_url(string url, string? sslMode, int port, SslMode expected)
    {
        var parsed = new NpgsqlConnectionStringBuilder(DeploymentSettings.PostgresFromUrl(url, sslMode));

        Assert.Equal(expected, parsed.SslMode);
        Assert.Equal(port, parsed.Port);
    }

    [Theory]
    [InlineData("mysql://u:p@db/app")]
    [InlineData("postgres://db/app")]
    [InlineData("postgres://u:p@db/")]
    [InlineData("not a url")]
    public void Unusable_database_urls_are_refused(string url)
    {
        Assert.Throws<InvalidOperationException>(() => DeploymentSettings.PostgresFromUrl(url));
    }

    [Fact]
    public void Unknown_ssl_modes_are_refused()
    {
        Assert.Throws<InvalidOperationException>(() => DeploymentSettings.PostgresFromUrl("postgres://u:p@db/app", "sometimes"));
    }

    [Theory]
    [InlineData("redis://red-staging:6379", "red-staging:6379,abortConnect=false")]
    [InlineData("redis://red-staging", "red-staging:6379,abortConnect=false")]
    [InlineData("rediss://default:s%2Fecret@cache.example:6380", "cache.example:6380,abortConnect=false,user=default,password=s/ecret,ssl=true")]
    [InlineData("redis://:secret@cache:7000", "cache:7000,abortConnect=false,password=secret")]
    public void Redis_urls_become_stackexchange_configuration(string url, string expected)
    {
        Assert.Equal(expected, DeploymentSettings.RedisFromUrl(url));
    }

    [Fact]
    public void Urls_win_over_connection_strings()
    {
        var configuration = Configuration(new()
        {
            ["ConnectionStrings:Postgres"] = "Host=127.0.0.1;Database=local;Username=u;Password=change-me",
            ["ConnectionStrings:Redis"] = "127.0.0.1:6379",
            ["DATABASE_URL"] = "postgres://u:p@db/app",
            ["POSTGRES_SSLMODE"] = "verify-full",
            ["REDIS_URL"] = "redis://red:6379",
        });

        Assert.Equal("db", new NpgsqlConnectionStringBuilder(DeploymentSettings.Postgres(configuration)).Host);
        Assert.Equal("red:6379,abortConnect=false", DeploymentSettings.Redis(configuration));
    }

    [Fact]
    public void Connection_strings_are_used_without_urls_and_missing_ones_are_refused()
    {
        var configuration = Configuration(new() { ["ConnectionStrings:Postgres"] = "Host=x;Database=y", ["ConnectionStrings:Redis"] = "r:1" });

        Assert.Equal("Host=x;Database=y", DeploymentSettings.Postgres(configuration));
        Assert.Equal("r:1", DeploymentSettings.Redis(configuration));
        Assert.Throws<InvalidOperationException>(() => DeploymentSettings.Postgres(Configuration(new())));
        Assert.Throws<InvalidOperationException>(() => DeploymentSettings.Redis(Configuration(new())));
    }

    [Fact]
    public void Development_is_never_checked()
    {
        var problems = DeploymentSettings.Problems(
            Environment("Development"),
            Configuration(new()),
            "Host=db.example;Database=v;Username=v;Password=change-me;SSL Mode=Disable");

        Assert.Empty(problems);
    }

    [Fact]
    public void Staging_with_generated_secrets_tls_and_a_proxy_passes()
    {
        var problems = DeploymentSettings.Problems(
            Environment("Staging"),
            Configuration(new() { ["Deployment:TrustedProxyHops"] = "2", ["Demo:Password"] = "a-generated-demo-secret-0123456789" }),
            DeploymentSettings.PostgresFromUrl("postgres://venueflow:k3Qx9vT2mLp8RwZ4@dpg-a/venueflow"));

        Assert.Empty(problems);
    }

    [Fact]
    public void Staging_refuses_local_only_settings_and_lists_every_problem()
    {
        var problems = DeploymentSettings.Problems(
            Environment("Staging"),
            Configuration(new() { ["Demo:Password"] = "short" }),
            "Host=dpg-a;Database=venueflow;Username=venueflow;Password=change-me;SSL Mode=Prefer");

        Assert.Equal(4, problems.Count);
        Assert.Contains(problems, problem => problem.Contains("placeholder", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("isn't encrypted", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("TrustedProxyHops", StringComparison.Ordinal));
        Assert.Contains(problems, problem => problem.Contains("Demo:Password", StringComparison.Ordinal));
        Assert.DoesNotContain(problems, problem => problem.Contains("change-me", StringComparison.Ordinal));
    }

    [Fact]
    public void A_database_on_the_same_machine_may_skip_tls()
    {
        var problems = DeploymentSettings.Problems(
            Environment("Production"),
            Configuration(new() { ["Deployment:TrustedProxyHops"] = "1" }),
            "Host=127.0.0.1;Database=v;Username=v;Password=k3Qx9vT2mLp8RwZ4;SSL Mode=Disable");

        Assert.Empty(problems);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("6")]
    [InlineData("two")]
    public void Proxy_hops_must_be_0_to_5(string value)
    {
        Assert.Throws<InvalidOperationException>(() =>
            DeploymentSettings.TrustedProxyHops(Configuration(new() { ["Deployment:TrustedProxyHops"] = value })));
    }

    private static IConfiguration Configuration(Dictionary<string, string?> values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    private static IHostEnvironment Environment(string name) => new FakeEnvironment { EnvironmentName = name };

    private sealed class FakeEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = "Production";

        public string ApplicationName { get; set; } = "VenueFlow.Api";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } =
            new Microsoft.Extensions.FileProviders.NullFileProvider();
    }
}
