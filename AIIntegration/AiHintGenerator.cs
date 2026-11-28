using Shared.Assessment.AI;

namespace AIIntegration;

internal sealed class AiHintGenerator : IAiHintGenerator
{
    private readonly IExternalAiProvider _provider;

    public AiHintGenerator(IExternalAiProvider provider)
    {
        _provider = provider;
    }

    /// <summary>True when some path of a route can write hints: the FastAPI endpoint, Gemini, or Claude.</summary>
    public bool IsConfigured => _provider.SupportsHints;

    public Task<GenerateHintsResponse> GenerateHintsAsync(
        GenerateHintsRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Items.Count == 0)
            throw new ArgumentException("At least one item is required", nameof(request));

        return _provider.GenerateHintsAsync(request, cancellationToken);
    }
}
