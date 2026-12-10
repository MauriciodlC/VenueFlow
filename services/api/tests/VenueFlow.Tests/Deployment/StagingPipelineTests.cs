using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace VenueFlow.Tests.Deployment;

/// <summary>
/// The API as staging runs it: environment Staging, platform URLs for the data
/// stores, two trusted proxy hops in front. Nothing here opens a database connection.
/// </summary>
public sealed class StagingPipelineTests
{
    [Fact]
    public async Task Plain_http_requests_are_redirected_to_https()
    {
        await using var factory = new StagingApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("http://staging.venueflow.example"),
        });

        using var response = await client.GetAsync(new Uri("/api/info", UriKind.Relative));

        Assert.Equal(HttpStatusCode.TemporaryRedirect, response.StatusCode);
        Assert.Equal("https://staging.venueflow.example/api/info", response.Headers.Location?.ToString());
    }

    [Fact]
    public async Task Requests_that_reached_the_edge_over_https_are_served_with_hsts()
    {
        await using var factory = new StagingApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("http://staging.venueflow.example"),
        });
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri("/api/info", UriKind.Relative));
        request.Headers.Add("X-Forwarded-Proto", "https");
        request.Headers.Add("X-Forwarded-For", "203.0.113.7, 10.0.0.5");

        using var response = await client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.TryGetValues("Strict-Transport-Security", out var hsts));
        Assert.Equal("max-age=86400", Assert.Single(hsts));
    }

    [Fact]
    public async Task Health_probes_over_plain_http_are_answered()
    {
        await using var factory = new StagingApiFactory();
        using var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("http://venueflow-api:8080"),
        });

        using var response = await client.GetAsync(new Uri("/health/live", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void Staging_refuses_to_start_with_local_only_settings()
    {
        using var factory = new StagingApiFactory(databaseUrl: "postgres://venueflow:change-me@dpg-staging-a/venueflow", sslMode: "disable");

        var error = Assert.Throws<InvalidOperationException>(() => factory.CreateClient());

        Assert.Contains("Refusing to start in Staging", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("change-me", error.Message, StringComparison.Ordinal);
    }

    private sealed class StagingApiFactory(
        string databaseUrl = "postgres://venueflow:k3Qx9vT2mLp8RwZ4@127.0.0.1:1/venueflow_test",
        string sslMode = "require") : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment("Staging");
            builder.UseSetting("DATABASE_URL", databaseUrl);
            builder.UseSetting("POSTGRES_SSLMODE", sslMode);
            builder.UseSetting("REDIS_URL", "redis://127.0.0.1:1");
            builder.UseSetting("Deployment:TrustedProxyHops", "2");
            builder.UseSetting("Operations:IntervalSeconds", "0");
        }
    }
}
