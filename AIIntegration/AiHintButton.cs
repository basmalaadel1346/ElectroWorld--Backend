using Shared.Assessment.AI;

namespace AIIntegration;

internal sealed class AiHintButton : IAiHintButton
{
    private readonly IExternalAiProvider _provider;

    public AiHintButton(IExternalAiProvider provider)
    {
        _provider = provider;
    }

    /// <summary>True when some path of a route can write hints: the FastAPI endpoint, Gemini, or Claude.</summary>
    public bool IsConfigured => _provider.SupportsHints;

    public Task<HintResponse> RequestHintAsync(HintRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.AttemptNumber < 1)
            throw new ArgumentException("AttemptNumber starts at 1", nameof(request));

        return _provider.RequestHintAsync(request, cancellationToken);
    }
}
