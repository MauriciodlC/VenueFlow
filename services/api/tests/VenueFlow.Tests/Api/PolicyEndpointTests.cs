using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using VenueFlow.Api.Policies;
using VenueFlow.Domain.Policies;
using VenueFlow.Infrastructure.Persistence;
using VenueFlow.Infrastructure.Policies;
using VenueFlow.Infrastructure.Search;
using VenueFlow.Infrastructure.Seeding;

namespace VenueFlow.Tests.Api;

/// <summary>The demo seed with a scriptable policy answer model (the mock when no script is set).</summary>
public sealed class PolicyApiFactory : SeededApiFactory
{
    public ScriptedPolicyClient Model { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.UseSetting("Ai:PermitPerMinute", "1000");
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<PolicyAnswerClient>();
            services.AddSingleton(provider => new PolicyAnswerClient(
                Model,
                provider.GetRequiredService<SearchIntentOptions>(),
                TimeProvider.System));
        });
    }
}

/// <summary>Answers with <see cref="Answer"/> (or throws <see cref="Failure"/>), else like the mock; counts calls.</summary>
public sealed class ScriptedPolicyClient : IChatClient
{
    private readonly MockPolicyChatClient _mock = new();

    public string? Answer { get; set; }

    public Exception? Failure { get; set; }

    public int Calls { get; private set; }

    public IReadOnlyList<ChatMessage> LastMessages { get; private set; } = [];

    public async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        Calls++;
        LastMessages = messages.ToList();
        if (Failure is not null)
        {
            throw Failure;
        }

        return Answer is null
            ? await _mock.GetResponseAsync(LastMessages, options, cancellationToken)
            : new ChatResponse(new ChatMessage(ChatRole.Assistant, Answer)) { ModelId = "scripted" };
    }

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> messages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var response = await GetResponseAsync(messages, options, cancellationToken);
        foreach (var update in response.ToChatResponseUpdates())
        {
            yield return update;
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }

    public void Reset()
    {
        Answer = null;
        Failure = null;
        Calls = 0;
        LastMessages = [];
    }
}

public sealed class PolicyEndpointTests(PolicyApiFactory factory) : IClassFixture<PolicyApiFactory>, IDisposable
{
    private static readonly Guid Riverside = DemoVenues.RiversideStudioId;
    private static readonly Guid Harbor = DemoVenues.HarborLoftId;

    public void Dispose() => factory.Model.Reset();

    [Fact]
    public async Task Guests_read_the_current_policies_of_a_published_venue()
    {
        using var client = factory.CreateClient();

        var policies = await client.GetFromJsonAsync<List<PolicyVersionResponse>>($"/api/venues/{Harbor}/policies");

        Assert.Equal(
            [PolicyKinds.ArrivalAndParking, PolicyKinds.Cancellation, PolicyKinds.FoodAndDrink],
            policies!.Select(policy => policy.Kind));
        Assert.All(policies!, policy => Assert.All(policy.Chunks, chunk =>
            Assert.InRange(chunk.Start + chunk.Length, 1, policy.Body.Length)));
    }

    [Fact]
    public async Task A_covered_question_gets_a_cited_answer_from_that_venue_only()
    {
        using var client = factory.CreateClient();

        var answer = await AskAsync(client, Riverside, "Do I get a refund if I cancel 48 hours before?");

        Assert.Equal(("answered", null), (answer.Status, answer.Reason));
        Assert.Matches(@"\[\d\]", answer.Answer!);
        Assert.NotEmpty(answer.Citations);
        Assert.All(answer.Citations, id => Assert.Contains(answer.Sources, source => source.SourceId == id && source.Cited));
        Assert.Equal(PolicyKinds.Cancellation, answer.Sources[0].Kind);
        Assert.Contains("refund", answer.Sources[0].MatchedTerms);
        Assert.Equal(("mock-hash-v1@256", true), (answer.Retrieval.EmbeddingModel, answer.Retrieval.UsedVectors));
        Assert.Equal(PolicyAnswerPrompt.Version, answer.Model!.PromptVersion);

        // Harbor's policies are never candidates for a Riverside question.
        var harborText = (await client.GetFromJsonAsync<List<PolicyVersionResponse>>($"/api/venues/{Harbor}/policies"))!
            .Select(policy => policy.Body).ToList();
        Assert.All(answer.Sources, source => Assert.DoesNotContain(harborText, body => body.Contains(source.Excerpt, StringComparison.Ordinal)));
        var sourcesMessage = factory.Model.LastMessages.Single(message => message.Text.StartsWith(PolicyAnswerPrompt.SourcesPrefix, StringComparison.Ordinal)).Text;
        Assert.DoesNotContain("Calle 9", sourcesMessage, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_uncovered_question_gets_no_answer_without_a_model_call()
    {
        using var client = factory.CreateClient();

        var answer = await AskAsync(client, Riverside, "Is there a swimming pool?");

        Assert.Equal(("no_answer", PolicyNoAnswerReasons.NoRelevantPolicy), (answer.Status, answer.Reason));
        Assert.Null(answer.Answer);
        Assert.Empty(answer.Sources);
        Assert.Null(answer.Model);
        Assert.Equal(0, factory.Model.Calls);
    }

    [Theory]
    [InlineData("""{"answer":"Cancel any time for a full refund.","noAnswer":false}""")]
    [InlineData("""{"answer":"Full refund up to 30 days before [1].","noAnswer":false}""")]
    [InlineData("""{"answer":"Full refund [9].","noAnswer":false}""")]
    [InlineData("""{"answer":"Full refund [1].","noAnswer":false,"refundMinor":0}""")]
    [InlineData("not json at all")]
    public async Task Answers_failing_the_checks_fall_back_to_the_sources(string modelOutput)
    {
        factory.Model.Answer = modelOutput;
        using var client = factory.CreateClient();

        var answer = await AskAsync(client, Riverside, "Can I get a refund if I cancel?");

        Assert.Equal(("no_answer", PolicyNoAnswerReasons.UnsupportedAnswer), (answer.Status, answer.Reason));
        Assert.Null(answer.Answer);
        Assert.Empty(answer.Citations);
        Assert.NotEmpty(answer.Sources);
        Assert.All(answer.Sources, source => Assert.False(source.Cited));
    }

    [Fact]
    public async Task A_model_outage_or_its_own_no_answer_still_lists_the_sources()
    {
        using var client = factory.CreateClient();
        factory.Model.Failure = new HttpRequestException("boom");
        var outage = await AskAsync(client, Riverside, "Can I get a refund if I cancel?");

        factory.Model.Failure = null;
        factory.Model.Answer = """{"answer":"","noAnswer":true}""";
        var declined = await AskAsync(client, Riverside, "Can I get a refund if I cancel?");

        Assert.Equal(PolicyNoAnswerReasons.AssistantUnavailable, outage.Reason);
        Assert.Equal(PolicyNoAnswerReasons.ModelNoAnswer, declined.Reason);
        Assert.NotEmpty(outage.Sources);
        Assert.NotEmpty(declined.Sources);
    }

    [Theory]
    [InlineData("", "question_required")]
    [InlineData("   ", "question_required")]
    public async Task Empty_or_long_questions_are_refused(string question, string code)
    {
        using var client = factory.CreateClient();

        using var response = await client.PostAsJsonAsync($"/api/venues/{Riverside}/policy-questions", new { question });
        using var tooLong = await client.PostAsJsonAsync($"/api/venues/{Riverside}/policy-questions", new { question = new string('a', PolicyAnswerSchema.MaxQuestionLength + 1) });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(code, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
        Assert.Contains("question_too_long", await tooLong.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Unpublished_and_unknown_venues_are_not_found_to_guests()
    {
        using var host = await factory.SignedInClientAsync("host@example.test");
        var (draft, _) = await host.CreateDraftAsync("Unlisted policy studio");
        using var publish = await PublishAsync(host, draft.Id, PolicyKinds.HouseRules, 0, "House rules", "Quiet after 20:00.");
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);

        using var guest = factory.CreateClient();
        foreach (var venueId in new[] { draft.Id, Guid.NewGuid() })
        {
            using var read = await guest.GetAsync($"/api/venues/{venueId}/policies");
            using var ask = await guest.PostAsJsonAsync($"/api/venues/{venueId}/policy-questions", new { question = "Quiet hours?" });
            Assert.Equal(HttpStatusCode.NotFound, read.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, ask.StatusCode);
        }
    }

    [Fact]
    public async Task Hosts_publish_versions_and_answers_use_only_the_current_one()
    {
        using var host = await factory.SignedInClientAsync("host@example.test");
        var (draft, etag) = await host.CreateCompleteDraftAsync("Versioned policy studio");
        using (var submitted = await host.SubmitAsync(draft, etag))
        {
            Assert.Equal(HttpStatusCode.OK, submitted.StatusCode);
        }

        // Listing status doesn't matter for hosts; guests only see published venues.
        using var first = await PublishAsync(host, draft, PolicyKinds.Safety, 0, "Safety", "## Exits\nThe fire exit is behind the kitchen.");
        var created = await first.Content.ReadFromJsonAsync<PublishPolicyResponse>();
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        Assert.Equal((true, 1, 1), (created!.Created, created.Policy.Version, created.EmbeddedChunks));

        using var same = await PublishAsync(host, draft, PolicyKinds.Safety, 1, "Safety ", "## Exits\nThe fire exit is behind the kitchen.\n");
        Assert.Equal(HttpStatusCode.OK, same.StatusCode);
        Assert.False((await same.Content.ReadFromJsonAsync<PublishPolicyResponse>())!.Created);

        using var second = await PublishAsync(host, draft, PolicyKinds.Safety, 1, "Safety", "## Exits\nThe fire exit is next to the stage.");
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);

        using var stale = await PublishAsync(host, draft, PolicyKinds.Safety, 1, "Safety", "## Exits\nSomewhere else.");
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Contains("stale_version", await stale.Content.ReadAsStringAsync(), StringComparison.Ordinal);

        var versions = await host.GetFromJsonAsync<List<PolicyVersionSummaryResponse>>($"/api/host/venues/{draft}/policies/{PolicyKinds.Safety}/versions");
        Assert.Equal([2, 1], versions!.Select(version => version.Version));
        var old = await host.GetFromJsonAsync<PolicyVersionResponse>($"/api/host/venues/{draft}/policies/{PolicyKinds.Safety}/versions/1");
        Assert.Contains("kitchen", old!.Body, StringComparison.Ordinal);
        var list = await host.GetFromJsonAsync<PolicyListResponse>($"/api/host/venues/{draft}/policies");
        Assert.Equal((PolicyKinds.Safety, 2), (list!.Items.Single().Kind, list.Items.Single().CurrentVersion));

        // There is no review route yet: approve in the database like the seed does.
        using (var scope = factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<VenueFlowDbContext>();
            (await db.Venues.SingleAsync(venue => venue.Id == draft)).Approve();
            await db.SaveChangesAsync();
        }

        using var guest = factory.CreateClient();
        var answer = await AskAsync(guest, draft, "Where is the fire exit?");
        Assert.Equal("answered", answer.Status);
        Assert.All(answer.Sources, source => Assert.Equal(2, source.Version));
        Assert.DoesNotContain("kitchen", answer.Answer!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Other_hosts_get_404_and_other_roles_403()
    {
        var path = $"/api/host/venues/{Riverside}/policies";
        using var other = await factory.SignedInClientAsync("other-host@example.test");
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await other.GetAsync($"{path}/{PolicyKinds.Cancellation}/versions/1")).StatusCode);
        using (var put = await PublishAsync(other, Riverside, PolicyKinds.Cancellation, 1, "Mine now", "Everything is free."))
        {
            Assert.Equal(HttpStatusCode.NotFound, put.StatusCode);
        }

        using var guest = await factory.SignedInClientAsync("guest@example.test");
        Assert.Equal(HttpStatusCode.Forbidden, (await guest.GetAsync(path)).StatusCode);
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);

        // The demo text is untouched.
        var current = await anonymous.GetFromJsonAsync<List<PolicyVersionResponse>>($"/api/venues/{Riverside}/policies");
        Assert.Equal(1, current!.Single(policy => policy.Kind == PolicyKinds.Cancellation).Version);
    }

    [Theory]
    [InlineData("pricing", "policy_kind_invalid")]
    [InlineData(PolicyKinds.Safety, "base_version_required")]
    public async Task Bad_kinds_and_missing_base_versions_are_refused(string kind, string code)
    {
        using var host = await factory.SignedInClientAsync("host@example.test");

        using var response = kind == PolicyKinds.Safety
            ? await host.PutAsJsonAsync($"/api/host/venues/{Riverside}/policies/{kind}", new { title = "Safety", body = "Exits." })
            : await PublishAsync(host, Riverside, kind, 0, "Prices", "Everything is free.");

        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Contains(code, await response.Content.ReadAsStringAsync(), StringComparison.Ordinal);
    }

    private static async Task<PolicyQuestionResponse> AskAsync(HttpClient client, Guid venueId, string question)
    {
        using var response = await client.PostAsJsonAsync($"/api/venues/{venueId}/policy-questions", new { question });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await response.Content.ReadFromJsonAsync<PolicyQuestionResponse>())!;
    }

    private static Task<HttpResponseMessage> PublishAsync(HttpClient client, Guid venueId, string kind, int baseVersion, string title, string body) =>
        client.PutAsJsonAsync($"/api/host/venues/{venueId}/policies/{kind}", new { baseVersion, title, body });
}
