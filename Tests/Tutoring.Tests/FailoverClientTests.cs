using AIIntegration;
using AIIntegration.Routing;
using AIIntegration.Tutoring;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;

namespace Tutoring.Tests;

/// <summary>
/// The promise of the routing: a learner whose request crossed a dying path gets an
/// answer from the next path of their route, not an error, and cannot tell which path
/// produced it. Here the route is the children's default, FastApi → Gemini.
///
/// The interesting half of these tests is what does NOT fail over. Failing over on
/// the wrong signal is worse than not failing over at all — it doubles the cost of
/// every refused question, and on a safety refusal it means asking a second
/// provider to answer something the first one deliberately declined.
/// </summary>
public class FailoverClientTests
{
    private static AiCircuitBreakerRegistry FreshBreakers() => AiRoutingTestKit.Breakers(threshold: 3);

    /// <summary>The breaker that watches the route's first path for the tutoring seam.</summary>
    private static AiCircuitBreaker PrimaryBreaker(AiCircuitBreakerRegistry breakers) =>
        breakers.For($"{AiSeams.Tutoring}:{AiProviders.FastApi}");

    private static RoutedAiTutorClient Build(
        FakeTutorClient primary, FakeTutorClient secondary, AiCircuitBreakerRegistry? breakers = null) =>
        AiRoutingTestKit.Tutor(primary, secondary, breakers ?? FreshBreakers());

    [Fact]
    public async Task AWorkingPrimaryMeansTheSecondaryIsNeverCalled()
    {
        var primary = FakeTutorClient.Answering("من الكتاب");
        var secondary = FakeTutorClient.Answering("من كلود");

        var response = await Build(primary, secondary).AskAsync(new AiTutorRequest());

        Assert.Equal("من الكتاب", response.Answer);
        Assert.Equal(1, primary.Calls);
        Assert.Equal(0, secondary.Calls);
    }

    [Fact]
    public async Task AThrowingPrimaryIsReplacedBySilently()
    {
        var primary = FakeTutorClient.Throwing();
        var secondary = FakeTutorClient.Answering("من كلود");

        var response = await Build(primary, secondary).AskAsync(new AiTutorRequest());

        // No exception reached the caller, and the answer is a real one. This is the
        // whole feature: "the backend doesn't return an error to the user".
        Assert.Equal("من كلود", response.Answer);
        Assert.False(response.FallbackRequired);
        Assert.Equal(1, primary.Calls);
        Assert.Equal(1, secondary.Calls);
    }

    [Fact]
    public async Task AFallbackRequiredAnswerIsNotAFailure()
    {
        var primary = FakeTutorClient.NeedingFallback();
        var secondary = FakeTutorClient.Answering("من كلود");

        var response = await Build(primary, secondary).AskAsync(new AiTutorRequest());

        // The provider ANSWERED; it just could not produce a real explanation. Retrying
        // on the other path would mostly re-ask a question that was already answered as
        // well as it can be, and pay for it twice.
        Assert.True(response.FallbackRequired);
        Assert.Equal(0, secondary.Calls);
    }

    [Fact]
    public async Task WithNoSecondaryConfiguredThePrimarysFailureReachesTheCaller()
    {
        var primary = FakeTutorClient.Throwing();
        var secondary = FakeTutorClient.Unconfigured();

        await Assert.ThrowsAsync<AiTutorServiceException>(
            () => Build(primary, secondary).AskAsync(new AiTutorRequest()));

        // The caller then shows its own fallback message — the behaviour this product
        // had before the second path existed.
        Assert.Equal(0, secondary.Calls);
    }

    [Fact]
    public async Task ALearnerWhoWalksAwayIsNotAProviderFailure()
    {
        var primary = FakeTutorClient.Throwing(new OperationCanceledException());
        var secondary = FakeTutorClient.Answering("من كلود");
        var breakers = FreshBreakers();

        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Build(primary, secondary, breakers).AskAsync(new AiTutorRequest(), cancelled.Token));

        // Nobody is left to serve, so there is nothing to fail over TO — and counting
        // this against the provider would open the breaker on a busy day when users
        // simply navigate away.
        Assert.Equal(0, secondary.Calls);
        Assert.Equal(0, PrimaryBreaker(breakers).ConsecutiveFailures);
    }

    [Fact]
    public async Task AnOpenCircuitSkipsThePrimaryEntirely()
    {
        var primary = FakeTutorClient.Throwing();
        var secondary = FakeTutorClient.Answering("من كلود");
        var breakers = FreshBreakers();

        var client = Build(primary, secondary, breakers);

        // Three failures is the threshold; each one still tries the primary first.
        for (var i = 0; i < 3; i++)
            await client.AskAsync(new AiTutorRequest());

        Assert.Equal(3, primary.Calls);
        Assert.Equal(AiCircuitState.Open, PrimaryBreaker(breakers).CircuitStateForTest());

        await client.AskAsync(new AiTutorRequest());

        // The fourth request does not pay the dead primary's timeout. That saving is
        // the entire reason the breaker exists — the failover alone would already have
        // produced the right answer, just slowly, on every request.
        Assert.Equal(3, primary.Calls);
        Assert.Equal(4, secondary.Calls);
    }

    [Fact]
    public async Task AnOpenCircuitStillTriesThePrimaryWhenThereIsNowhereElseToGo()
    {
        var primary = FakeTutorClient.Throwing();
        var secondary = FakeTutorClient.Unconfigured();
        var client = Build(primary, secondary, FreshBreakers());

        for (var i = 0; i < 3; i++)
            await Assert.ThrowsAsync<AiTutorServiceException>(() => client.AskAsync(new AiTutorRequest()));

        await Assert.ThrowsAsync<AiTutorServiceException>(() => client.AskAsync(new AiTutorRequest()));

        // Skipping the primary would be choosing certain failure over a slow attempt.
        Assert.Equal(4, primary.Calls);
    }

    [Fact]
    public async Task AnUnconfiguredPrimaryGoesStraightToTheSecondary()
    {
        var primary = FakeTutorClient.Unconfigured();
        var secondary = FakeTutorClient.Answering("من كلود");

        var response = await Build(primary, secondary).AskAsync(new AiTutorRequest());

        Assert.Equal("من كلود", response.Answer);
        Assert.Equal(0, primary.Calls);
    }

    [Fact]
    public async Task WithNoPathConfiguredForTheAudienceTheCallIsUnavailable()
    {
        var client = Build(FakeTutorClient.Unconfigured(), FakeTutorClient.Unconfigured());

        Assert.False(client.IsConfigured);

        // An AiTutorServiceException, so the caller shows its own fallback: with routes
        // per audience, "configured for somebody" no longer means "configured for this
        // learner", and a university student whose only path is down must degrade, not 500.
        await Assert.ThrowsAsync<AiTutorServiceException>(() => client.AskAsync(new AiTutorRequest()));
    }

    [Fact]
    public void ItIsConfiguredWhenEitherPathIs()
    {
        Assert.True(Build(FakeTutorClient.Answering("x"), FakeTutorClient.Unconfigured()).IsConfigured);
        Assert.True(Build(FakeTutorClient.Unconfigured(), FakeTutorClient.Answering("x")).IsConfigured);
        Assert.False(Build(FakeTutorClient.Unconfigured(), FakeTutorClient.Unconfigured()).IsConfigured);
    }

    [Fact]
    public async Task HealthIsAskedOfThePrimaryFirstAndStopsOnAYes()
    {
        var primary = FakeTutorClient.Answering("x");
        var secondary = FakeTutorClient.Answering("y");

        Assert.True(await Build(primary, secondary).IsHealthyAsync());

        Assert.Equal(1, primary.HealthChecks);
        Assert.Equal(0, secondary.HealthChecks);
    }

    [Fact]
    public async Task HealthFallsThroughToTheSecondaryWhenThePrimaryIsSick()
    {
        var primary = FakeTutorClient.Answering("x", healthy: false);
        var secondary = FakeTutorClient.Answering("y");

        Assert.True(await Build(primary, secondary).IsHealthyAsync());

        Assert.Equal(1, primary.HealthChecks);
        Assert.Equal(1, secondary.HealthChecks);
    }

    /// <summary>
    /// A stand-in for either path. Only the tutor endpoint and the health probe are
    /// exercised: the decorator routes all six through one private method, so testing
    /// them all would test the same six lines six times.
    /// </summary>
    private sealed class FakeTutorClient : IAiTutorClient
    {
        private readonly string? _answer;
        private readonly Exception? _throws;
        private readonly bool _fallbackRequired;
        private readonly bool _healthy;

        private FakeTutorClient(
            bool configured, string? answer, Exception? throws, bool fallbackRequired, bool healthy)
        {
            IsConfigured = configured;
            _answer = answer;
            _throws = throws;
            _fallbackRequired = fallbackRequired;
            _healthy = healthy;
        }

        public bool IsConfigured { get; }

        public int Calls { get; private set; }

        public int HealthChecks { get; private set; }

        public static FakeTutorClient Answering(string answer, bool healthy = true) =>
            new(true, answer, null, false, healthy);

        public static FakeTutorClient NeedingFallback() =>
            new(true, string.Empty, null, true, true);

        public static FakeTutorClient Throwing(Exception? exception = null) =>
            new(true, null, exception ?? new AiTutorServiceException("down"), false, false);

        public static FakeTutorClient Unconfigured() =>
            new(false, null, null, false, false);

        public Task<bool> IsHealthyAsync(CancellationToken cancellationToken = default)
        {
            HealthChecks++;
            return Task.FromResult(_healthy);
        }

        public Task<AiTutorResponse> AskAsync(
            AiTutorRequest request, CancellationToken cancellationToken = default)
        {
            Calls++;

            if (_throws is not null)
                return Task.FromException<AiTutorResponse>(_throws);

            return Task.FromResult(new AiTutorResponse
            {
                Answer = _answer ?? string.Empty,
                Confidence = 0.8,
                FallbackRequired = _fallbackRequired
            });
        }

        public Task<AiConversationResponse> ContinueConversationAsync(
            AiConversationRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AiCircuitHintResponse> GetCircuitHintsAsync(
            AiCircuitHintRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AiProjectHelpResponse> GetProjectHelpAsync(
            AiProjectHelpRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AiHomeRecommendationResponse> GetHomeRecommendationAsync(
            AiHomeRecommendationRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<AiGameRecommendationResponse> GetGameRecommendationAsync(
            AiGameRecommendationRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}

internal static class BreakerTestExtensions
{
    /// <summary>The breaker's state without taking the half-open probe slot.</summary>
    public static AiCircuitState CircuitStateForTest(this AiCircuitBreaker breaker) => breaker.State;
}
