using AIIntegration;
using AIIntegration.Routing;
using AIIntegration.Tutoring;
using Shared.Assessment.AI;

namespace Tutoring.Tests;

/// <summary>
/// The assessment seam (hints, the Hint button, essay grading) routes like the tutor:
/// children FastApi → Gemini by default, so a FastAPI outage no longer stops every hint
/// and essay grade. "Primary" below is FastApi, "secondary" Gemini.
///
/// Same rule as the tutor's tests: the interesting half is what does NOT fail over.
/// A Skipped is a decision; failing over on it would ask a second provider to grade or
/// hint something the first one declined.
/// </summary>
public class AssessmentSeamFailoverTests
{
    private static AiCircuitBreakerRegistry Breakers(int threshold = 3) => AiRoutingTestKit.Breakers(threshold);

    private static RoutedExternalAiProvider Build(
        FakeAssessmentProvider primary, FakeAssessmentProvider secondary, AiCircuitBreakerRegistry? breakers = null) =>
        AiRoutingTestKit.Assessment(primary, secondary, breakers ?? Breakers());

    private static string Key(string seam) => $"{seam}:{AiProviders.FastApi}";

    private static EssayEvaluationRequest Essays() => new()
    {
        RequestId = Guid.NewGuid(),
        Items = [new EssayRequestItem { ItemId = "1", MaxPoints = 2, StudentAnswer = new() { Text = "x" } }]
    };

    [Fact]
    public async Task AWorkingPrimaryMeansTheSecondaryIsNeverCalled()
    {
        var primary = FakeAssessmentProvider.Grading(points: 2);
        var secondary = FakeAssessmentProvider.Grading(points: 0);

        var response = await Build(primary, secondary).EvaluateEssaysAsync(Essays());

        Assert.Equal(2, response.Results.Single().Points);
        Assert.Equal(0, secondary.Calls);
    }

    [Fact]
    public async Task AThrowingPrimaryIsReplacedSilently_SoTheEssayIsGradedInsteadOfWaiting()
    {
        var primary = FakeAssessmentProvider.Throwing();
        var secondary = FakeAssessmentProvider.Grading(points: 1);

        var response = await Build(primary, secondary).EvaluateEssaysAsync(Essays());

        Assert.Equal(1, response.Results.Single().Points);
        Assert.Equal(1, primary.Calls);
        Assert.Equal(1, secondary.Calls);
    }

    [Fact]
    public async Task ASkippedResultIsADecision_NotAFailure()
    {
        var primary = FakeAssessmentProvider.Skipping();
        var secondary = FakeAssessmentProvider.Grading(points: 2);

        var response = await Build(primary, secondary).EvaluateEssaysAsync(Essays());

        Assert.Equal(AiResultStatuses.Skipped, response.Results.Single().Status);
        Assert.Equal(0, secondary.Calls);
    }

    [Fact]
    public async Task TheCallerCancellingIsNotCountedAndNotRetried()
    {
        using var cts = new CancellationTokenSource();
        var primary = FakeAssessmentProvider.CancellingWith(cts);
        var secondary = FakeAssessmentProvider.Grading(points: 2);
        var breakers = Breakers(threshold: 1);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => Build(primary, secondary, breakers).EvaluateEssaysAsync(Essays(), cts.Token));

        Assert.Equal(0, secondary.Calls);
        Assert.Equal(AiCircuitState.Closed, breakers.For(Key(AiSeams.AssessmentEssays)).State);
    }

    [Fact]
    public async Task AnUnconfiguredPrimaryGoesStraightToTheSecondary()
    {
        // The common deployment after Phase A: no FastAPI essay endpoint, a Claude key.
        var primary = FakeAssessmentProvider.Unconfigured();
        var secondary = FakeAssessmentProvider.Grading(points: 2);

        var provider = Build(primary, secondary);

        Assert.True(provider.SupportsEssayEvaluation);
        Assert.Equal(2, (await provider.EvaluateEssaysAsync(Essays())).Results.Single().Points);
        Assert.Equal(0, primary.Calls);
    }

    [Fact]
    public async Task NeitherPathConfiguredIsUnavailable_NotASilentEmptyAnswer()
    {
        var provider = Build(FakeAssessmentProvider.Unconfigured(), FakeAssessmentProvider.Unconfigured());

        Assert.False(provider.SupportsHints);
        Assert.False(provider.SupportsEssayEvaluation);

        // A failure the caller already handles (the essay stays Pending), not an empty answer.
        await Assert.ThrowsAsync<Shared.Tutoring.AiTutorServiceException>(() => provider.EvaluateEssaysAsync(Essays()));
    }

    [Fact]
    public async Task HintsAndEssaysHaveIndependentBreakers()
    {
        // On the FastAPI path they are different endpoints. A dead essay endpoint must
        // not divert every Hint-button press to Claude.
        var breakers = Breakers(threshold: 1);
        var primary = FakeAssessmentProvider.Throwing();
        var secondary = FakeAssessmentProvider.Grading(points: 1);

        await Build(primary, secondary, breakers).EvaluateEssaysAsync(Essays());

        Assert.Equal(AiCircuitState.Open, breakers.For(Key(AiSeams.AssessmentEssays)).State);
        Assert.Equal(AiCircuitState.Closed, breakers.For(Key(AiSeams.AssessmentHints)).State);
        Assert.Equal(AiCircuitState.Closed, breakers.For(Key(AiSeams.Tutoring)).State);
    }

    [Fact]
    public async Task AnOpenCircuitSkipsThePrimaryWhileThereIsASecondary()
    {
        var breakers = Breakers(threshold: 1);
        var primary = FakeAssessmentProvider.Throwing();
        var secondary = FakeAssessmentProvider.Grading(points: 1);
        var provider = Build(primary, secondary, breakers);

        await provider.EvaluateEssaysAsync(Essays());   // opens the breaker
        await provider.EvaluateEssaysAsync(Essays());   // goes straight to the secondary

        Assert.Equal(1, primary.Calls);
        Assert.Equal(2, secondary.Calls);
    }

    [Fact]
    public void SupportFollowsEitherPath_PerTask()
    {
        var hintsOnly = FakeAssessmentProvider.Grading(points: 0, essays: false);
        var essaysOnly = FakeAssessmentProvider.Grading(points: 0, hints: false);

        var provider = Build(hintsOnly, essaysOnly);

        Assert.True(provider.SupportsHints);
        Assert.True(provider.SupportsEssayEvaluation);
    }

    [Fact]
    public async Task TheHintButtonFailsOverToo()
    {
        var primary = FakeAssessmentProvider.Throwing();
        var secondary = FakeAssessmentProvider.Grading(points: 0);

        var hint = await Build(primary, secondary).RequestHintAsync(new HintRequest { AttemptNumber = 1 });

        Assert.Equal("hint from secondary", hint.Hint);
    }

    [Fact]
    public async Task AHungPrimaryRunsOutOfItsOwnDeadline_AndTheSecondaryStillAnswers()
    {
        var breakers = Breakers(threshold: 1);
        var hung = new HangingProvider();
        var secondary = FakeAssessmentProvider.Grading(points: 2);

        var provider = AiRoutingTestKit.Assessment(hung, secondary, breakers, perPathTimeout: TimeSpan.FromSeconds(2));

        // The caller's own deadline is far away: only the primary's runs out.
        using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var response = await provider.EvaluateEssaysAsync(Essays(), caller.Token);

        Assert.Equal(2, response.Results.Single().Points);
        Assert.Equal(1, secondary.Calls);

        // Counted as the primary's failure (threshold 1 → open), not as the caller cancelling.
        Assert.Equal(AiCircuitState.Open, breakers.For(Key(AiSeams.AssessmentEssays)).State);
    }

    /// <summary>A primary that never answers until it is cancelled — an outage that does not fail fast.</summary>
    private sealed class HangingProvider : IExternalAiProvider
    {
        public bool SupportsHints => true;

        public bool SupportsEssayEvaluation => true;

        public async Task<GenerateHintsResponse> GenerateHintsAsync(GenerateHintsRequest request, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }

        public async Task<HintResponse> RequestHintAsync(HintRequest request, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }

        public async Task<EssayEvaluationResponse> EvaluateEssaysAsync(EssayEvaluationRequest request, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("unreachable");
        }
    }

    /// <summary>A scripted provider. Counts calls; never touches a network.</summary>
    private sealed class FakeAssessmentProvider : IExternalAiProvider
    {
        private readonly Func<CancellationToken, Exception?> _fail;
        private readonly string _status;
        private readonly int _points;

        private FakeAssessmentProvider(
            bool hints, bool essays, string status, int points, Func<CancellationToken, Exception?> fail)
        {
            SupportsHints = hints;
            SupportsEssayEvaluation = essays;
            _status = status;
            _points = points;
            _fail = fail;
        }

        public int Calls { get; private set; }

        public bool SupportsHints { get; }

        public bool SupportsEssayEvaluation { get; }

        public static FakeAssessmentProvider Grading(int points, bool hints = true, bool essays = true) =>
            new(hints, essays, AiResultStatuses.Ok, points, _ => null);

        public static FakeAssessmentProvider Skipping() =>
            new(true, true, AiResultStatuses.Skipped, 0, _ => null);

        public static FakeAssessmentProvider Throwing() =>
            new(true, true, AiResultStatuses.Ok, 0, _ => new HttpRequestException("down"));

        public static FakeAssessmentProvider Unconfigured() =>
            new(false, false, AiResultStatuses.Ok, 0, _ => null);

        public static FakeAssessmentProvider CancellingWith(CancellationTokenSource cts) =>
            new(true, true, AiResultStatuses.Ok, 0, token =>
            {
                cts.Cancel();
                return new OperationCanceledException(token);
            });

        public Task<GenerateHintsResponse> GenerateHintsAsync(
            GenerateHintsRequest request, CancellationToken cancellationToken = default)
        {
            Call(cancellationToken);
            return Task.FromResult(new GenerateHintsResponse());
        }

        public Task<HintResponse> RequestHintAsync(HintRequest request, CancellationToken cancellationToken = default)
        {
            Call(cancellationToken);
            return Task.FromResult(new HintResponse { Status = _status, Hint = "hint from secondary" });
        }

        public Task<EssayEvaluationResponse> EvaluateEssaysAsync(
            EssayEvaluationRequest request, CancellationToken cancellationToken = default)
        {
            Call(cancellationToken);

            return Task.FromResult(new EssayEvaluationResponse
            {
                Results = request.Items
                    .Select(i => new EssayEvaluationResult
                    {
                        ItemId = i.ItemId,
                        Status = _status,
                        Points = _status == AiResultStatuses.Ok ? _points : null,
                        Feedback = _status == AiResultStatuses.Ok ? "ok" : null
                    })
                    .ToList()
            });
        }

        private void Call(CancellationToken token)
        {
            Calls++;

            if (_fail(token) is { } failure)
                throw failure;
        }
    }
}
