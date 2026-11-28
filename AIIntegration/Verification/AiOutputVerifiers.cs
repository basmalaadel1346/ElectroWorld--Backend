using AIIntegration.Assessment;
using AIIntegration.Prompts;
using Shared.Assessment.AI;
using Shared.Tutoring.Contracts;

namespace AIIntegration.Verification;

/// <summary>
/// The checks the verify-and-fix loop runs on a model's reply before it is used. Each
/// returns the problems in words a model can act on ("question 12 has no result"),
/// never the learner's text. The backend still re-checks everything afterwards — these
/// exist so most bad replies are FIXED by the model instead of dropped by the backend.
/// </summary>
internal static class AiOutputVerifiers
{
    /// <summary>
    /// Longest hint accepted — the backend's own limit (<c>Assessment:MaxHintLength</c>,
    /// 400 by default). A looser check here would pass hints the backend then drops,
    /// when one fix turn could have shortened them.
    /// </summary>
    public const int MaxHintLength = 400;

    // ----------------------------------------------------------- assessment

    public static IReadOnlyList<string> HintBatch(
        ModelHintBatchOutput output, GenerateHintsRequest request, IHintLeakCheck? leaks)
    {
        var problems = new List<string>();
        var byId = request.Items.ToDictionary(i => i.QuestionId);
        var seen = new HashSet<int>();

        foreach (var item in output.Results)
        {
            // A result for an id nobody asked about, or a second one for the same id, is
            // simply dropped by the mapping — not worth a fix turn.
            if (!byId.TryGetValue(item.QuestionId, out var asked) || !seen.Add(item.QuestionId))
                continue;

            if (IsSkipped(item.Status))
                continue;

            if (!IsOk(item.Status))
            {
                problems.Add($"Question_id {item.QuestionId} has status '{Short(item.Status)}'; use Ok or Skipped.");
                continue;
            }

            problems.AddRange(HintProblems(
                $"question_id {item.QuestionId}", item.Hint,
                CorrectText(asked.Options, asked.Reference.CorrectOptionId),
                IsBinary(asked.QuestionType, asked.Options.Count),
                OtherText(asked.Options, asked.Reference.CorrectOptionId),
                leaks));
        }

        foreach (var missing in byId.Keys.Where(id => !seen.Contains(id)))
            problems.Add($"Question_id {missing} has no result. Give one result per question.");

        return problems;
    }

    public static IReadOnlyList<string> SingleHint(ModelSingleHintOutput output, HintRequest request, IHintLeakCheck? leaks)
    {
        if (IsSkipped(output.Status))
            return [];

        if (!IsOk(output.Status))
            return [$"The status '{Short(output.Status)}' is not allowed; use Ok or Skipped."];

        var options = request.Question.Options;
        var correctId = request.Question.CorrectAnswer?.OptionId ?? 0;

        return HintProblems(
            "the hint", output.Hint,
            request.Question.CorrectAnswer?.Text ?? CorrectText(options, correctId),
            IsBinary(request.Question.Type, options.Count),
            OtherText(options, correctId),
            leaks);
    }

    public static IReadOnlyList<string> EssayGrades(ModelEssayGradesOutput output, EssayEvaluationRequest request)
    {
        var problems = new List<string>();
        var byId = request.Items.ToDictionary(i => i.ItemId, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var grade in output.Results)
        {
            var id = grade.ItemId?.Trim();

            // Invented and duplicate results are dropped by the mapping, as for hints.
            if (id is null || !byId.TryGetValue(id, out var asked) || !seen.Add(id))
                continue;

            if (IsSkipped(grade.Status))
                continue;

            if (!IsOk(grade.Status))
            {
                problems.Add($"Item_id '{id}' has status '{Short(grade.Status)}'; use Ok or Skipped.");
                continue;
            }

            if (grade.Points is not int points)
                problems.Add($"Item_id '{id}' has no points. Give a whole number from 0 to {asked.MaxPoints}.");
            else if (points < 0 || points > asked.MaxPoints)
                problems.Add($"Item_id '{id}' was given {points} points; the scale is 0 to {asked.MaxPoints}.");

            if (string.IsNullOrWhiteSpace(grade.Feedback))
                problems.Add($"Item_id '{id}' has no feedback. Explain the grade to the learner.");

            // Confidence is monitoring only and is clamped by the mapping: not a problem.
        }

        foreach (var missing in byId.Keys.Where(id => !seen.Contains(id)))
            problems.Add($"Item_id '{missing}' has no result. Give one result per essay.");

        return problems;
    }

    // ----------------------------------------------------------- tutoring

    public static IReadOnlyList<string> Answer(ModelAnswerOutput output) =>
        string.IsNullOrWhiteSpace(output.Answer)
            ? ["The answer is empty. Answer the learner's question."]
            : [];

    public static IReadOnlyList<string> Conversation(ModelConversationOutput output)
    {
        var problems = new List<string>();

        if (string.IsNullOrWhiteSpace(output.Feedback))
            problems.Add("The feedback is empty. Respond to the learner's answer.");

        if (!AiAnswerEvaluations.All.Contains(output.AnswerEvaluation?.Trim() ?? "", StringComparer.OrdinalIgnoreCase))
            problems.Add($"answer_evaluation must be one of: {string.Join(", ", AiAnswerEvaluations.All)}.");

        if (!AiNextActions.All.Contains(output.NextAction?.Trim() ?? "", StringComparer.OrdinalIgnoreCase))
            problems.Add($"next_action must be one of: {string.Join(", ", AiNextActions.All)}.");
        else if (!string.Equals(output.NextAction?.Trim(), AiNextActions.Finish, StringComparison.OrdinalIgnoreCase)
                 && string.IsNullOrWhiteSpace(output.NextQuestion))
            problems.Add("next_action asks for another turn but next_question is empty. Ask the next question, or finish.");

        return problems;
    }

    public static IReadOnlyList<string> CircuitHints(ModelHintsOutput output) =>
        output.Hints.Any(h => !string.IsNullOrWhiteSpace(h))
            ? []
            : ["There are no hints. Give one to three short hints."];

    public static IReadOnlyList<string> Game(ModelGameOutput output) =>
        AiGameTypes.All.Contains(output.GameType?.Trim() ?? "", StringComparer.OrdinalIgnoreCase)
            ? []
            : [$"game_type must be one of: {string.Join(", ", AiGameTypes.All)}."];

    // ----------------------------------------------------------- helpers

    private static IReadOnlyList<string> HintProblems(
        string label, string? hint, string? correctText, bool binary, string? otherText, IHintLeakCheck? leaks)
    {
        if (string.IsNullOrWhiteSpace(hint))
            return [$"The hint for {label} is empty. Write a hint, or mark it Skipped with a reason."];

        if (hint.Trim().Length > MaxHintLength)
            return [$"The hint for {label} is too long ({hint.Trim().Length} characters); keep it under {MaxHintLength}."];

        if (leaks is not null && leaks.RevealsAnswer(hint, correctText, binary, otherText))
            return [$"The hint for {label} gives the correct answer away. Rewrite it so it guides without naming, quoting, "
                    + "paraphrasing or pointing at the correct option."];

        return [];
    }

    private static bool IsOk(string? status) =>
        string.IsNullOrWhiteSpace(status) || string.Equals(status.Trim(), AiResultStatuses.Ok, StringComparison.OrdinalIgnoreCase);

    private static bool IsSkipped(string? status) =>
        string.Equals(status?.Trim(), AiResultStatuses.Skipped, StringComparison.OrdinalIgnoreCase);

    private static bool IsBinary(string? questionType, int optionCount) =>
        string.Equals(questionType, "TrueFalse", StringComparison.OrdinalIgnoreCase) || optionCount == 2;

    private static string? CorrectText(IReadOnlyList<AiOption> options, int correctId) =>
        options.FirstOrDefault(o => o.OptionId == correctId)?.Text;

    private static string? OtherText(IReadOnlyList<AiOption> options, int correctId) =>
        options.Count == 2 ? options.FirstOrDefault(o => o.OptionId != correctId)?.Text : null;

    /// <summary>A model-written value, clipped and stripped to identifier characters — safe to echo back.</summary>
    private static string Short(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return "(empty)";

        var safe = new string(value.Trim().Take(30).Where(c => char.IsLetterOrDigit(c) || c is '_' or '-').ToArray());
        return safe.Length == 0 ? "(unprintable)" : safe;
    }
}
