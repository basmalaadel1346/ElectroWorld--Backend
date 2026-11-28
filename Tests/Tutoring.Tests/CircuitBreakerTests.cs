using AIIntegration.Tutoring;

namespace Tutoring.Tests;

/// <summary>
/// The breaker's job is not to stop failures — the failover already handles those.
/// It is to stop the deployment paying the dead provider's full timeout on every
/// single request while it is down. These tests are about that: when it stops
/// trying, when it tries again, and how many callers get through when it does.
/// </summary>
public class CircuitBreakerTests
{
    private static AiCircuitBreaker Breaker(
        FakeTimeProvider time, int threshold = 3, int openSeconds = 60) =>
        new(threshold, TimeSpan.FromSeconds(openSeconds), time);

    [Fact]
    public void AFreshBreakerLetsEverythingThrough()
    {
        var breaker = Breaker(new FakeTimeProvider());

        Assert.True(breaker.ShouldTry());
        Assert.Equal(AiCircuitState.Closed, breaker.State);
    }

    [Fact]
    public void FailuresBelowTheThresholdDoNotOpenIt()
    {
        var breaker = Breaker(new FakeTimeProvider(), threshold: 3);

        breaker.RecordFailure();
        breaker.RecordFailure();

        // Two of three. A provider that hiccups twice is not a provider that is down,
        // and giving up on it here would send traffic to the other path for a minute
        // over nothing.
        Assert.Equal(AiCircuitState.Closed, breaker.State);
        Assert.True(breaker.ShouldTry());
    }

    [Fact]
    public void TheThresholdFailureOpensIt()
    {
        var breaker = Breaker(new FakeTimeProvider(), threshold: 3);

        breaker.RecordFailure();
        breaker.RecordFailure();
        breaker.RecordFailure();

        Assert.Equal(AiCircuitState.Open, breaker.State);
        Assert.False(breaker.ShouldTry());
        Assert.Equal(3, breaker.ConsecutiveFailures);
    }

    [Fact]
    public void ASuccessBeforeTheThresholdForgetsTheFailures()
    {
        var breaker = Breaker(new FakeTimeProvider(), threshold: 3);

        breaker.RecordFailure();
        breaker.RecordFailure();
        breaker.RecordSuccess();
        breaker.RecordFailure();
        breaker.RecordFailure();

        // CONSECUTIVE failures, not failures. Two, then one good answer, then two more
        // is a provider that is working; counting all four would open the breaker on a
        // healthy service under load.
        Assert.Equal(AiCircuitState.Closed, breaker.State);
        Assert.Equal(2, breaker.ConsecutiveFailures);
    }

    [Fact]
    public void AfterTheOpenWindowExactlyOneCallerProbes()
    {
        var time = new FakeTimeProvider();
        var breaker = Breaker(time, threshold: 1, openSeconds: 60);

        breaker.RecordFailure();
        Assert.False(breaker.ShouldTry());

        time.Advance(TimeSpan.FromSeconds(61));

        Assert.Equal(AiCircuitState.HalfOpen, breaker.State);

        // One probe, and one only. A herd of probes against a service that is still
        // recovering is how a recovering service gets knocked over again.
        Assert.True(breaker.ShouldTry());
        Assert.False(breaker.ShouldTry());
        Assert.False(breaker.ShouldTry());
    }

    [Fact]
    public void ASuccessfulProbeClosesIt()
    {
        var time = new FakeTimeProvider();
        var breaker = Breaker(time, threshold: 1, openSeconds: 60);

        breaker.RecordFailure();
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.True(breaker.ShouldTry());

        breaker.RecordSuccess();

        Assert.Equal(AiCircuitState.Closed, breaker.State);
        Assert.True(breaker.ShouldTry());
        Assert.Equal(0, breaker.ConsecutiveFailures);
    }

    [Fact]
    public void AFailedProbeReopensItForAFullWindow()
    {
        var time = new FakeTimeProvider();
        var breaker = Breaker(time, threshold: 1, openSeconds: 60);

        breaker.RecordFailure();
        time.Advance(TimeSpan.FromSeconds(61));
        Assert.True(breaker.ShouldTry());

        breaker.RecordFailure();

        // The clock restarts. Without this, every later request would find the window
        // already elapsed and probe again — which is exactly the per-request timeout
        // the breaker exists to prevent.
        Assert.Equal(AiCircuitState.Open, breaker.State);
        Assert.False(breaker.ShouldTry());

        time.Advance(TimeSpan.FromSeconds(59));
        Assert.False(breaker.ShouldTry());

        time.Advance(TimeSpan.FromSeconds(2));
        Assert.True(breaker.ShouldTry());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void ANonSensicalThresholdBecomesOne(int threshold)
    {
        // A threshold of 0 read literally means "open before anything has failed",
        // which would send every request to the secondary for ever. Clamped instead.
        var breaker = Breaker(new FakeTimeProvider(), threshold);

        Assert.True(breaker.ShouldTry());

        breaker.RecordFailure();

        Assert.Equal(AiCircuitState.Open, breaker.State);
    }

    [Fact]
    public void ANonSensicalWindowFallsBackToAMinute()
    {
        var time = new FakeTimeProvider();
        var breaker = new AiCircuitBreaker(1, TimeSpan.Zero, time);

        breaker.RecordFailure();

        // Zero would mean "probe on the very next request", i.e. no breaker at all.
        Assert.False(breaker.ShouldTry());

        time.Advance(TimeSpan.FromSeconds(61));
        Assert.True(breaker.ShouldTry());
    }

    /// <summary>
    /// A clock the test drives. The breaker takes a TimeProvider for exactly this
    /// reason: the alternative is a test that sleeps for a minute.
    /// </summary>
    private sealed class FakeTimeProvider : TimeProvider
    {
        private long _timestamp;

        public override long GetTimestamp() => _timestamp;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public void Advance(TimeSpan by) => _timestamp += by.Ticks;
    }
}
