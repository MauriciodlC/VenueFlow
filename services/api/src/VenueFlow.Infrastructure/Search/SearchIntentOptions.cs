namespace VenueFlow.Infrastructure.Search;

/// <summary>
/// Settings for the search-intent parser (configuration section <c>Ai</c>).
/// <list type="bullet">
/// <item><c>mock</c> (default): deterministic keyword parser, no network.</item>
/// <item><c>hosted</c>: an OpenAI-compatible chat completions API; needs <see cref="BaseUrl"/> (https), <see cref="Model"/> and <see cref="ApiKey"/>.</item>
/// <item><c>local</c>: the same protocol on a loopback address (for example a local model server); the key is optional.</item>
/// <item><c>off</c>: parse-intent answers 503 and guests use the filter form.</item>
/// </list>
/// </summary>
public sealed class SearchIntentOptions
{
    public const string Mock = "mock";
    public const string Hosted = "hosted";
    public const string Local = "local";
    public const string Off = "off";

    public string Provider { get; set; } = Mock;

    public string? BaseUrl { get; set; }

    public string? Model { get; set; }

    public string? ApiKey { get; set; }

    /// <summary>
    /// Embedding model for venue policy passages on the hosted/local provider
    /// (same endpoint and key). Unset: the deterministic mock embedder.
    /// </summary>
    public string? EmbeddingModel { get; set; }

    /// <summary>How long one model call may take before the guest is sent to the filter form.</summary>
    public int TimeoutSeconds { get; set; } = 8;

    /// <summary>Parse requests allowed per signed-in account (or per client address) per minute.</summary>
    public int PermitPerMinute { get; set; } = 10;

    /// <summary>Model calls allowed per UTC day across all guests; 0 = no daily cap.</summary>
    public int DailyCallBudget { get; set; } = 2000;

    /// <summary>Throws when the settings can't work, so a bad deployment fails at startup.</summary>
    public void Validate()
    {
        if (Provider is not (Mock or Hosted or Local or Off))
        {
            throw new InvalidOperationException($"Ai:Provider must be {Mock}, {Hosted}, {Local} or {Off}.");
        }

        if (TimeoutSeconds is < 1 or > 60)
        {
            throw new InvalidOperationException("Ai:TimeoutSeconds must be 1-60.");
        }

        if (PermitPerMinute is < 1 or > 10_000 || DailyCallBudget < 0)
        {
            throw new InvalidOperationException("Ai:PermitPerMinute must be 1-10000 and Ai:DailyCallBudget 0 or more.");
        }

        if (EmbeddingModel is { Length: > 80 })
        {
            throw new InvalidOperationException("Ai:EmbeddingModel must be at most 80 characters.");
        }

        if (Provider is Hosted or Local)
        {
            if (!Uri.TryCreate(BaseUrl, UriKind.Absolute, out var endpoint) || string.IsNullOrWhiteSpace(Model))
            {
                throw new InvalidOperationException("Ai:BaseUrl (absolute URL) and Ai:Model are required for the hosted and local providers.");
            }

            if (Provider == Hosted && (endpoint.Scheme != Uri.UriSchemeHttps || string.IsNullOrWhiteSpace(ApiKey)))
            {
                throw new InvalidOperationException("The hosted provider needs an https Ai:BaseUrl and Ai:ApiKey.");
            }

            if (Provider == Local && !endpoint.IsLoopback)
            {
                throw new InvalidOperationException("The local provider only talks to a loopback Ai:BaseUrl.");
            }
        }
    }
}
