using Shared.Assessment.AI;

namespace AIIntegration;

internal sealed class AiEssayEvaluator : IAiEssayEvaluator
{
    private readonly IExternalAiProvider _provider;

    public AiEssayEvaluator(IExternalAiProvider provider)
    {
        _provider = provider;
    }

    /// <summary>True when some path of a route can grade: the FastAPI endpoint, Gemini, or Claude.</summary>
    public bool IsConfigured => _provider.SupportsEssayEvaluation;

    public Task<EssayEvaluationResponse> EvaluateAsync(
        EssayEvaluationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Items.Count == 0)
            throw new ArgumentException("At least one item is required", nameof(request));

        return _provider.EvaluateEssaysAsync(request, cancellationToken);
    }
}
