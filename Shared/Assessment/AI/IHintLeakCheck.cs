namespace Shared.Assessment.AI;

/// <summary>
/// "Does this hint give the answer away?" — the assessment module's own leak rule
/// (<c>HintSafety</c>), offered to the AI integration so a leaking hint is caught while
/// the model can still be asked to fix it, not only after the call when the hint can
/// only be dropped.
/// </summary>
public interface IHintLeakCheck
{
    /// <param name="hint">The hint as the model wrote it.</param>
    /// <param name="correctOptionText">The correct option's text, if it has one.</param>
    /// <param name="isBinaryChoice">True/False and other two-option questions, where any verdict leaks.</param>
    /// <param name="otherOptionText">The other option of a binary question.</param>
    bool RevealsAnswer(string hint, string? correctOptionText, bool isBinaryChoice, string? otherOptionText);
}
