using System.ClientModel;
using System.Diagnostics;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using OpenAI;
using VenueFlow.Domain;
using VenueFlow.Domain.Policies;
using VenueFlow.Infrastructure.Search;

namespace VenueFlow.Infrastructure.Policies;

/// <summary>Why a question got no answer; the guest still sees the retrieved passages.</summary>
public static class PolicyNoAnswerReasons
{
    /// <summary>No passage of the venue's current policies matched; no model was called.</summary>
    public const string NoRelevantPolicy = "no_relevant_policy";

    /// <summary>The model said the passages don't answer the question.</summary>
    public const string ModelNoAnswer = "model_no_answer";

    /// <summary>The model's answer failed the format or citation check and was thrown away.</summary>
    public const string UnsupportedAnswer = "unsupported_answer";

    /// <summary>Answers are switched off (<c>Ai:Provider=off</c>).</summary>
    public const string AssistantOff = "assistant_off";

    /// <summary>The model timed out, failed or the daily budget is used up.</summary>
    public const string AssistantUnavailable = "assistant_unavailable";
}

public sealed record PolicyAnswerModel(string Provider, string Model, string PromptVersion, string PromptHash);

/// <summary>An answer that passed <see cref="PolicyCitations.Check"/>, or the no-answer fallback.</summary>
public sealed record PolicyAnswerResult(
    bool Answered,
    string? Reason,
    string? Answer,
    IReadOnlyList<int> CitedSourceIds,
    PolicyRetrieval Retrieval,
    PolicyAnswerModel? Model);

/// <summary>The answer model (keyed so it never replaces the search-intent model) and its daily budget.</summary>
public sealed class PolicyAnswerClient(IChatClient? client, SearchIntentOptions options, TimeProvider clock)
{
    public const string ServiceKey = "policies";

    private readonly Lock _budgetLock = new();
    private DateOnly _budgetDay;
    private int _callsToday;

    public IChatClient? Client => options.Provider == SearchIntentOptions.Off ? null : client;

    public bool TryTakeFromDailyBudget()
    {
        if (options.DailyCallBudget == 0)
        {
            return true;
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
                return false;
            }

            _callsToday++;
            return true;
        }
    }
}

/// <summary>
/// Answers a guest's question about one venue from that venue's current
/// published policies: retrieve passages, ask the model with prompt
/// <see cref="PolicyAnswerPrompt.Version"/>, then show the answer only if it
/// passes the strict JSON read and the citation check. Every other path ends
/// in a no-answer result that still lists the passages, so the guest can read
/// the policy text itself. Nothing here writes to the database. Logs carry
/// outcome codes and timing only, never the question or policy text.
/// </summary>
public sealed class PolicyAssistant(
    PolicyRetriever retriever,
    PolicyAnswerClient answerClient,
    SearchIntentOptions options,
    ILogger<PolicyAssistant> logger)
{
    public async Task<PolicyAnswerResult> AskAsync(Guid venueId, string question, CancellationToken cancellationToken)
    {
        var started = Stopwatch.GetTimestamp();
        var retrieval = await retriever.RetrieveAsync(venueId, question, cancellationToken);
        if (retrieval.Passages.Count == 0)
        {
            return NoAnswer(PolicyNoAnswerReasons.NoRelevantPolicy, retrieval, null, started);
        }

        var client = answerClient.Client;
        if (client is null)
        {
            return NoAnswer(PolicyNoAnswerReasons.AssistantOff, retrieval, null, started);
        }

        if (!answerClient.TryTakeFromDailyBudget())
        {
            return NoAnswer(PolicyNoAnswerReasons.AssistantUnavailable, retrieval, null, started, "daily_budget_exhausted");
        }

        var chatOptions = new ChatOptions
        {
            Temperature = 0,
            MaxOutputTokens = 500,
            ResponseFormat = ChatResponseFormat.ForJsonSchema(
                PolicyAnswerPrompt.Schema,
                "policy_answer",
                "A cited answer from the given venue policy sources, or noAnswer."),
        };
        if (options.Model is { Length: > 0 } configured && options.Provider != SearchIntentOptions.Mock)
        {
            chatOptions.ModelId = configured;
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(options.TimeoutSeconds));
        ChatResponse response;
        try
        {
            response = await client.GetResponseAsync(
                PolicyAnswerPrompt.Messages(question, retrieval.Passages),
                chatOptions,
                timeout.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return NoAnswer(PolicyNoAnswerReasons.AssistantUnavailable, retrieval, null, started, "timeout");
        }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            logger.LogWarning("Policy answer provider failed with {ErrorType}.", error.GetType().Name);
            return NoAnswer(PolicyNoAnswerReasons.AssistantUnavailable, retrieval, null, started, "provider_error");
        }

        var model = new PolicyAnswerModel(
            options.Provider,
            response.ModelId ?? chatOptions.ModelId ?? MockPolicyChatClient.ModelId,
            PolicyAnswerPrompt.Version,
            PolicyAnswerPrompt.Hash);

        ModelPolicyAnswer parsed;
        try
        {
            parsed = ModelPolicyAnswerReader.Read(response.Text);
        }
        catch (DomainException error)
        {
            return NoAnswer(PolicyNoAnswerReasons.UnsupportedAnswer, retrieval, model, started, error.Code);
        }

        if (parsed.NoAnswer)
        {
            return NoAnswer(PolicyNoAnswerReasons.ModelNoAnswer, retrieval, model, started);
        }

        var check = PolicyCitations.Check(
            parsed.Answer,
            retrieval.Passages.ToDictionary(passage => passage.SourceId, passage => passage.Text));
        if (!check.Valid)
        {
            return NoAnswer(PolicyNoAnswerReasons.UnsupportedAnswer, retrieval, model, started, check.Problem);
        }

        Log("answered", null, started, retrieval);
        return new PolicyAnswerResult(true, null, parsed.Answer, check.CitedSourceIds, retrieval, model);
    }

    private PolicyAnswerResult NoAnswer(
        string reason,
        PolicyRetrieval retrieval,
        PolicyAnswerModel? model,
        long started,
        string? detail = null)
    {
        Log(reason, detail, started, retrieval);
        return new PolicyAnswerResult(false, reason, null, [], retrieval, model);
    }

    private void Log(string outcome, string? detail, long started, PolicyRetrieval retrieval) =>
        logger.LogInformation(
            "Policy question {Outcome} ({Detail}) with {Passages} of {Candidates} passage(s), vectors {UsedVectors}, in {ElapsedMs} ms (prompt {PromptVersion}).",
            outcome,
            detail ?? "-",
            retrieval.Passages.Count,
            retrieval.Candidates,
            retrieval.UsedVectors,
            (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
            PolicyAnswerPrompt.Version);
}

public static class PolicyServiceCollectionExtensions
{
    /// <summary>
    /// Registers publishing, retrieval and the policy assistant. The answer model
    /// follows <see cref="SearchIntentOptions.Provider"/>; vectors come from
    /// <see cref="SearchIntentOptions.EmbeddingModel"/> on the hosted/local
    /// provider, else from the deterministic <see cref="MockHashEmbeddingGenerator"/>.
    /// Call after <c>AddSearchIntent</c> (which validates and registers the options).
    /// </summary>
    public static IServiceCollection AddPolicyAssistant(this IServiceCollection services, SearchIntentOptions options)
    {
        var remote = options.Provider is SearchIntentOptions.Hosted or SearchIntentOptions.Local;
        OpenAIClient OpenAi() => new(
            new ApiKeyCredential(string.IsNullOrWhiteSpace(options.ApiKey) ? "local" : options.ApiKey),
            new OpenAIClientOptions
            {
                Endpoint = new Uri(options.BaseUrl!),
                NetworkTimeout = TimeSpan.FromSeconds(options.TimeoutSeconds),
            });

        switch (options.Provider)
        {
            case SearchIntentOptions.Mock:
                services.AddKeyedSingleton<IChatClient, MockPolicyChatClient>(PolicyAnswerClient.ServiceKey);
                break;
            case SearchIntentOptions.Hosted:
            case SearchIntentOptions.Local:
                services.AddKeyedSingleton<IChatClient>(
                    PolicyAnswerClient.ServiceKey,
                    (_, _) => OpenAi().GetChatClient(options.Model!).AsIChatClient());
                break;
        }

        if (remote && options.EmbeddingModel is { Length: > 0 } embeddingModel)
        {
            services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>>(_ =>
                OpenAi().GetEmbeddingClient(embeddingModel).AsIEmbeddingGenerator());
            services.AddSingleton(new PolicyEmbedderSettings(embeddingModel, options.TimeoutSeconds));
        }
        else
        {
            services.AddSingleton<IEmbeddingGenerator<string, Embedding<float>>, MockHashEmbeddingGenerator>();
            services.AddSingleton(new PolicyEmbedderSettings(
                $"{MockHashEmbeddingGenerator.ModelId}@{MockHashEmbeddingGenerator.Dimensions}",
                options.TimeoutSeconds));
        }

        services.AddSingleton(provider => new PolicyAnswerClient(
            provider.GetKeyedService<IChatClient>(PolicyAnswerClient.ServiceKey),
            options,
            provider.GetRequiredService<TimeProvider>()));
        services.AddSingleton<PolicyEmbedder>();
        services.AddScoped<PolicyPublisher>();
        services.AddScoped<PolicyRetriever>();
        services.AddScoped<PolicyAssistant>();
        return services;
    }
}
