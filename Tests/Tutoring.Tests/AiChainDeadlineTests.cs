using AIIntegration.Routing;
using AIIntegration.Tutoring;
using Microsoft.Extensions.Logging.Abstractions;
using Shared.Tutoring;

namespace Tutoring.Tests;

/// <summary>
/// Each path's deadline, and how a failure is named. A learner's own key gets its own,
/// longer deadline (Ai:Assessment:UserKey*TimeoutSeconds) instead of the 5 s every other
/// non-last path gets — and a key the provider refused is reported as "rejected", so the
/// learner's screen can say "your key was refused" instead of "something went wrong".
/// </summary>
public class AiChainDeadlineTests
{
    private static readonly AiCircuitBreakerRegistry Breakers = new(3, TimeSpan.FromSeconds(60));

    [Fact]
    public async Task APathWithItsOwnDeadlineIsGivenItsFullTime()
    {
        var chain = new AiChainPolicy("test-seam", failover: true, NullLogger.Instance);

        // 300 ms of work: well past the shared 100 ms deadline, inside its own 2 s.
        var route = new List<AiCandidate<string>>
        {
            new("UserKey", "slow-own-key", true, Breakers.For("test-seam:userkey:1"), Timeout: TimeSpan.FromSeconds(2)),
            new("Gemini", "gemini", true, Breakers.For("test-seam:gemini-a"))
        };

        var answer = await chain.RunAsync("hints", route, Call, CancellationToken.None, perAttemptTimeout: TimeSpan.FromMilliseconds(100));

        Assert.Equal("slow-own-key", answer);
    }

    [Fact]
    public async Task APathWithoutOneIsCutAtTheSharedDeadline_AndTheNextPathAnswers()
    {
        var chain = new AiChainPolicy("test-seam", failover: true, NullLogger.Instance);

        var route = new List<AiCandidate<string>>
        {
            new("FastApi", "slow-own-key", true, Breakers.For("test-seam:fastapi-b")),
            new("Gemini", "gemini", true, Breakers.For("test-seam:gemini-b"))
        };

        var answer = await chain.RunAsync("hints", route, Call, CancellationToken.None, perAttemptTimeout: TimeSpan.FromMilliseconds(100));

        Assert.Equal("gemini", answer);
    }

    [Theory]
    [InlineData("The UserKey path refused the API key (401) for hints.")]
    [InlineData("The Gemini path refused the API key (400) for key-check.")]
    [InlineData("The OpenAI path rejected the tutor request (401).")]
    public void ARefusedKeyIsReportedAsRejected(string message) =>
        Assert.Equal("rejected", AiOutcomes.Describe(new AiTutorServiceException(message)));

    [Fact]
    public void OtherFailuresKeepTheirOwnNames()
    {
        Assert.Equal("rate_limited", AiOutcomes.Describe(new AiTutorServiceException("The Gemini path was rate limited for hints.")));
        Assert.Equal("timeout", AiOutcomes.Describe(new AiTutorServiceException("The OpenAI path timed out for hints.")));
        Assert.Equal("failed", AiOutcomes.Describe(new AiTutorServiceException("The Gemini path failed server-side for hints.")));
    }

    private static async Task<string> Call(string client, CancellationToken cancellationToken)
    {
        if (client == "slow-own-key")
            await Task.Delay(TimeSpan.FromMilliseconds(300), cancellationToken);

        return client;
    }
}
