using Shared.Assessment.AI;

namespace AssessmentBL.Services
{
    /// <summary>
    /// <see cref="HintSafety"/> behind the Shared contract, so the AI integration's
    /// verify-and-fix loop applies exactly the rule the backend applies afterwards.
    /// </summary>
    public sealed class HintLeakCheck : IHintLeakCheck
    {
        public bool RevealsAnswer(string hint, string? correctOptionText, bool isBinaryChoice, string? otherOptionText) =>
            HintSafety.RevealsAnswer(hint, correctOptionText, isBinaryChoice, otherOptionText);
    }
}
