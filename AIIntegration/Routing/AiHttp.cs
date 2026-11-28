namespace AIIntegration.Routing;

/// <summary>
/// The one HTTP client the Gemini, OpenAI and learner-key connections share. One
/// handler with a bounded connection lifetime (DNS changes are picked up), no timeout of
/// its own (every call sets its deadline), never disposed — it lives as long as the
/// process, which is what a shared HttpClient is for.
/// </summary>
internal static class AiHttp
{
    public static HttpClient Shared { get; } = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(5)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };
}
