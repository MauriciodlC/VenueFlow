using System.ClientModel;
using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenAI;
using VenueFlow.Domain;
using VenueFlow.Domain.Search;

namespace VenueFlow.Infrastructure.Search;

/// <summary>A parse the guest can review: validated filters plus what produced them.</summary>
public sealed record ParsedSearchIntent(
    SearchIntentResult Result,
    string Provider,
    string Model,
    string PromptVersion,
    string PromptHash);

/// <summary>The model can't answer now (switched off, over budget, timed out or failing); the filter form still works.</summary>
public sealed class SearchIntentUnavailableException(string reason)
    : Exception("Filter suggestions are unavailable right now.")
{
    /// <summary><c>disabled</c>, <c>daily_budget_exhausted</c>, <c>timeout</c> or <c>provider_error</c>.</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// Asks the configured <see cref="IChatClient"/> for schema
/// <see cref="SearchIntentSchema.Version"/> JSON, reads it strictly and resolves
/// it with <see cref="SearchIntentResolver"/>. The model is never told about
/// venues, rooms, slots or prices, and nothing here touches inventory. Logs
/// carry the outcome and timing only, never the guest's sentence.
/// </summary>
public sealed class SearchIntentParser(
    SearchIntentOptions options,
    TimeProvider clock,
    ILogger<SearchIntentParser> logger,
    IChatClient? chatClient = null)
{
    private readonly Lock _budgetLock = new();
    private DateOnly _budgetDay;
    private int _callsToday;

    public bool Enabled => chatClient is not null && options.Provider != SearchIntentOptions.Off;

    public async Task<ParsedSearchIntent> ParseAsync(
        string query,
        IReadOnlyCollection<string> knownCities,
        DateOnly today,
        DateOnly latestDate,
        string timeZoneId,
        CancellationToken cancellationToken)
    {
        if (!Enabled)
        {
            throw new SearchIntentUnavailableException("disabled");
        }

        TakeFromDailyBudget();

        var chatOptions = new ChatOptions
        {
            Temperature = 0,
            MaxOutputTokens = 300,
            ResponseFormat = ChatResponseFormat.ForJsonSchema(
                SearchIntentPrompt.Schema,
                "search_intent",
                "Search filters extracted from one guest sentence."),
        };
        if (options.Model is { Length: > 0 } model && options.Provider != SearchIntentOptions.Mock)
        {
            chatOptions.ModelId = model;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        var started = Stopwatch.GetTimestamp();
        ChatResponse response;
        try
        {
            response = await chatClient!.GetResponseAsync(
                SearchIntentPrompt.Messages(query, knownCities),
                chatOptions,
                timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            Log("timeout", started);
            throw new SearchIntentUnavailableException("timeout");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            // The exception text can echo the request; keep only its type.
            logger.LogWarning("Search intent provider failed with {ErrorType}.", error.GetType().Name);
            Log("provider_error", started);
            throw new SearchIntentUnavailableException("provider_error");
        }

        ModelSearchIntent intent;
        try
        {
            intent = ModelSearchIntentReader.Read(response.Text);
        }
        catch (DomainException)
        {
            Log("model_output_invalid", started);
            throw;
        }

        var result = SearchIntentResolver.Resolve(intent, knownCities, today, latestDate, timeZoneId);
        Log("parsed", started, response.Usage);
        return new ParsedSearchIntent(
            result,
            options.Provider,
            response.ModelId ?? chatOptions.ModelId ?? MockIntentChatClient.ModelId,
            SearchIntentPrompt.Version,
            SearchIntentPrompt.Hash);
    }

    private void TakeFromDailyBudget()
    {
        if (options.DailyCallBudget == 0)
        {
            return;
        }

        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        lock (_budgetLock)
        {
            if (day != _budgetDay)
            {
                _budgetDay = day;
                _callsToday = 0;
            }

            if (_callsToday >= options.DailyCallBudget)
            {
                throw new SearchIntentUnavailableException("daily_budget_exhausted");
            }

            _callsToday++;
        }
    }

    private void Log(string outcome, long started, UsageDetails? usage = null) =>
        logger.LogInformation(
            "Search intent {Outcome} by {Provider} in {ElapsedMs} ms (prompt {PromptVersion}, tokens in {InputTokens} out {OutputTokens}).",
            outcome,
            options.Provider,
            (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            SearchIntentPrompt.Version,
            usage?.InputTokenCount,
            usage?.OutputTokenCount);
}

public static class SearchIntentServiceCollectionExtensions
{
    /// <summary>Registers the parser and the chat client for <see cref="SearchIntentOptions.Provider"/>.</summary>
    public static IServiceCollection AddSearchIntent(this IServiceCollection services, SearchIntentOptions options)
    {
        options.Validate();
        services.AddSingleton(options);

        switch (options.Provider)
        {
            case SearchIntentOptions.Mock:
                services.AddSingleton<IChatClient, MockIntentChatClient>();
                break;
            case SearchIntentOptions.Hosted:
            case SearchIntentOptions.Local:
                services.AddSingleton<IChatClient>(_ =>
                {
                    var client = new OpenAIClient(
                        new ApiKeyCredential(string.IsNullOrWhiteSpace(options.ApiKey) ? "local" : options.ApiKey),
                        new OpenAIClientOptions
                        {
                            Endpoint = new Uri(options.BaseUrl!),
                            NetworkTimeout = TimeSpan.FromSeconds(options.TimeoutSeconds),
                        });
                    return client.GetChatClient(options.Model!).AsIChatClient();
                });
                break;
        }

        services.AddSingleton<SearchIntentParser>();
        return services;
    }
}
