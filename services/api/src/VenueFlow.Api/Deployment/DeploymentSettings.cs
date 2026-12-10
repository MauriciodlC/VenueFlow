using Npgsql;

namespace VenueFlow.Api.Deployment;

/// <summary>
/// Turns the settings a hosting platform hands out into the connection strings the
/// API uses, and refuses settings that are only meant for a developer machine when
/// the API runs anywhere else (Staging, Production).
/// </summary>
/// <remarks>
/// Managed PostgreSQL and Redis usually come as URLs (<c>DATABASE_URL</c>,
/// <c>REDIS_URL</c>). When they are set they win over
/// <c>ConnectionStrings:Postgres</c>/<c>ConnectionStrings:Redis</c>, so one image runs
/// locally and on the platform without a wrapper script.
/// </remarks>
public static class DeploymentSettings
{
    public const string DatabaseUrlKey = "DATABASE_URL";
    public const string DatabaseSslModeKey = "POSTGRES_SSLMODE";
    public const string RedisUrlKey = "REDIS_URL";
    public const string TrustedProxyHopsKey = "Deployment:TrustedProxyHops";

    /// <summary>Passwords that only ever appear in examples and the local appsettings.</summary>
    private static readonly string[] PlaceholderSecrets = ["change-me", "changeme", "password", "postgres", "venueflow"];

    private static readonly SslMode[] EncryptedModes = [SslMode.Require, SslMode.VerifyCA, SslMode.VerifyFull];

    /// <summary>The PostgreSQL connection string: <c>DATABASE_URL</c> if set, else <c>ConnectionStrings:Postgres</c>.</summary>
    public static string Postgres(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var url = configuration[DatabaseUrlKey];
        if (!string.IsNullOrWhiteSpace(url))
        {
            return PostgresFromUrl(url, configuration[DatabaseSslModeKey]);
        }

        return configuration.GetConnectionString("Postgres")
            ?? throw new InvalidOperationException($"Set {DatabaseUrlKey} or ConnectionStrings:Postgres.");
    }

    /// <summary>The Redis configuration string: <c>REDIS_URL</c> if set, else <c>ConnectionStrings:Redis</c>.</summary>
    public static string Redis(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var url = configuration[RedisUrlKey];
        if (!string.IsNullOrWhiteSpace(url))
        {
            return RedisFromUrl(url);
        }

        return configuration.GetConnectionString("Redis")
            ?? throw new InvalidOperationException($"Set {RedisUrlKey} or ConnectionStrings:Redis.");
    }

    /// <summary>
    /// Converts <c>postgres://user:password@host:port/database</c> (or <c>postgresql://</c>)
    /// to an Npgsql connection string. The SSL mode comes from <paramref name="sslMode"/>
    /// (libpq names: disable, allow, prefer, require, verify-ca, verify-full), defaulting
    /// to <c>require</c>; an <c>sslmode</c> query parameter in the URL is used when no
    /// separate setting is given.
    /// </summary>
    public static string PostgresFromUrl(string url, string? sslMode = null)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("postgres" or "postgresql"))
        {
            throw new InvalidOperationException($"{DatabaseUrlKey} must be a postgres:// or postgresql:// URL.");
        }

        var database = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
        if (string.IsNullOrEmpty(uri.Host) || string.IsNullOrEmpty(database) || string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new InvalidOperationException($"{DatabaseUrlKey} must name a host, a user and a database.");
        }

        var userInfo = uri.UserInfo.Split(':', 2);
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = uri.IsDefaultPort || uri.Port < 0 ? 5432 : uri.Port,
            Database = database,
            Username = Uri.UnescapeDataString(userInfo[0]),
            Password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : null,
            SslMode = ParseSslMode(sslMode ?? QueryValue(uri, "sslmode") ?? "require"),
        };
        return builder.ConnectionString;
    }

    /// <summary>
    /// Converts <c>redis://[user:password@]host:port</c> or <c>rediss://…</c> (TLS) to a
    /// StackExchange.Redis configuration string. <c>abortConnect=false</c>: Redis is an
    /// advisory cache, so the API starts and keeps retrying while it is away.
    /// </summary>
    public static string RedisFromUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("redis" or "rediss") || string.IsNullOrEmpty(uri.Host))
        {
            throw new InvalidOperationException($"{RedisUrlKey} must be a redis:// or rediss:// URL with a host.");
        }

        var port = uri.IsDefaultPort || uri.Port < 0 ? 6379 : uri.Port;
        var parts = new List<string> { $"{uri.Host}:{port}", "abortConnect=false" };
        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            var userInfo = uri.UserInfo.Split(':', 2);
            if (userInfo.Length == 2)
            {
                if (userInfo[0].Length > 0)
                {
                    parts.Add($"user={Uri.UnescapeDataString(userInfo[0])}");
                }

                parts.Add($"password={Uri.UnescapeDataString(userInfo[1])}");
            }
            else
            {
                parts.Add($"password={Uri.UnescapeDataString(userInfo[0])}");
            }
        }

        if (uri.Scheme == "rediss")
        {
            parts.Add("ssl=true");
        }

        return string.Join(',', parts);
    }

    /// <summary>
    /// Problems that make a deployed (non-Development) API unsafe to start: a placeholder
    /// database password, an unencrypted database connection to another host, no trusted
    /// proxy for HTTPS, or the model provider pointed at a hosted service without a key.
    /// Empty when everything is fine. Development and Testing are never checked.
    /// </summary>
    public static IReadOnlyList<string> Problems(IHostEnvironment environment, IConfiguration configuration, string postgres)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(configuration);
        if (environment.IsDevelopment() || environment.IsEnvironment("Testing"))
        {
            return [];
        }

        var problems = new List<string>();
        NpgsqlConnectionStringBuilder database;
        try
        {
            database = new NpgsqlConnectionStringBuilder(postgres);
        }
        catch (ArgumentException)
        {
            return ["The PostgreSQL connection string can't be read."];
        }

        if (string.IsNullOrEmpty(database.Password) || PlaceholderSecrets.Contains(database.Password, StringComparer.OrdinalIgnoreCase))
        {
            problems.Add("The PostgreSQL password is empty or a placeholder; use the secret the platform generated.");
        }

        if (!IsLoopback(database.Host) && !EncryptedModes.Contains(database.SslMode))
        {
            problems.Add($"The PostgreSQL connection to {database.Host} isn't encrypted; set {DatabaseSslModeKey} to require, verify-ca or verify-full.");
        }

        if (TrustedProxyHops(configuration) < 1)
        {
            problems.Add($"{TrustedProxyHopsKey} must be 1 or more: TLS ends at the proxy, which tells the API the request was HTTPS.");
        }

        var demoPassword = configuration["Demo:Password"];
        if (!string.IsNullOrEmpty(demoPassword) && (demoPassword.Length < 16 || PlaceholderSecrets.Contains(demoPassword, StringComparer.OrdinalIgnoreCase)))
        {
            problems.Add("Demo:Password must be a generated secret of at least 16 characters outside Development.");
        }

        return problems;
    }

    /// <summary>Stops startup with every problem from <see cref="Problems"/> (never with secret values).</summary>
    public static void ThrowIfUnsafe(IHostEnvironment environment, IConfiguration configuration, string postgres)
    {
        var problems = Problems(environment, configuration, postgres);
        if (problems.Count > 0)
        {
            throw new InvalidOperationException(
                $"Refusing to start in {environment.EnvironmentName}: " + string.Join(" ", problems));
        }
    }

    /// <summary>
    /// How many proxies in front of the API append to <c>X-Forwarded-For</c> and set
    /// <c>X-Forwarded-Proto</c> (for example the platform edge plus the web server's
    /// <c>/api/</c> proxy = 2). 0 (the default) ignores forwarded headers entirely.
    /// </summary>
    public static int TrustedProxyHops(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var value = configuration[TrustedProxyHopsKey];
        if (string.IsNullOrWhiteSpace(value))
        {
            return 0;
        }

        return int.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, out var hops) && hops is >= 0 and <= 5
            ? hops
            : throw new InvalidOperationException($"{TrustedProxyHopsKey} must be a whole number from 0 to 5.");
    }

    private static SslMode ParseSslMode(string value) => value.Trim().ToLowerInvariant() switch
    {
        "disable" => SslMode.Disable,
        "allow" => SslMode.Allow,
        "prefer" => SslMode.Prefer,
        "require" => SslMode.Require,
        "verify-ca" => SslMode.VerifyCA,
        "verify-full" => SslMode.VerifyFull,
        _ => throw new InvalidOperationException($"{DatabaseSslModeKey} must be disable, allow, prefer, require, verify-ca or verify-full."),
    };

    private static string? QueryValue(Uri uri, string name)
    {
        foreach (var pair in uri.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var keyValue = pair.Split('=', 2);
            if (keyValue.Length == 2 && string.Equals(Uri.UnescapeDataString(keyValue[0]), name, StringComparison.OrdinalIgnoreCase))
            {
                return Uri.UnescapeDataString(keyValue[1]);
            }
        }

        return null;
    }

    private static bool IsLoopback(string? host) =>
        host is "localhost" or "127.0.0.1" or "::1" || (host?.StartsWith('/') ?? false);
}
