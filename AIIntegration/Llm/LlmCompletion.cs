using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Shared.Tutoring;

namespace AIIntegration.Llm;

/// <summary>
/// Checks a model's answer before anyone uses it. Returns what is wrong with it, in
/// words the model can act on; an empty list means the answer is usable.
/// </summary>
internal delegate IReadOnlyList<string> LlmVerifier<in T>(T output);

/// <summary>
/// The verify-and-fix loop around every direct model call:
///
/// 1. <b>Call.</b> A refusal is returned as-is — it is a decision, and asking again
///    until a model agrees would be shopping for an answer it declined on safety
///    grounds.
/// 2. <b>Parse</b> the JSON, and <b>verify</b> it with the seam's own rules (every
///    question answered, points within the scale, a hint that does not give the answer
///    away, a game type the app can open …).
/// 3. <b>Fix.</b> If either step fails, the model gets the SAME request again with its
///    previous reply and the list of problems appended, and is asked for a corrected
///    reply. Up to <c>Ai:VerifyFix:MaxAttempts</c> times (1 by default).
/// 4. Still wrong → <see cref="AiTutorServiceException"/>. The routing chain treats that
///    like an outage of this provider and tries the next one, so an answer that never
///    passes verification never reaches a learner.
///
/// Why a fix turn and not just a retry: most failures are near misses — one id
/// forgotten, a grade of 6 on a 5-point essay, a hint that quotes the option. Telling
/// the model exactly what was wrong fixes those in one cheap call, where a blind retry
/// often repeats the same mistake.
///
/// The fix turn is a single user turn (original request + previous reply + problems),
/// not a multi-turn conversation, so it means the same thing on every provider.
/// Nothing from the reply is logged — only the feature, the attempt and how many
/// problems there were.
/// </summary>
internal static class LlmCompletion
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = null,
        PropertyNameCaseInsensitive = false
    };

    /// <summary>Longest previous reply echoed back in a fix turn — enough for any of our schemas.</summary>
    private const int MaxEchoedChars = 12_000;

    public static async Task<LlmResult<T>> CompleteAsync<T>(
        ILlmConnection connection,
        LlmCall call,
        LlmVerifier<T>? verify,
        int maxFixAttempts,
        ILogger logger,
        CancellationToken cancellationToken)
        where T : class
    {
        var attempt = 0;
        var current = call;

        while (true)
        {
            var reply = await connection.SendAsync(current, cancellationToken);

            if (reply.Refused)
                return LlmResult<T>.Declined(reply.RefusalCategory);

            var (value, problems) = ParseAndVerify(reply.Text, verify);

            if (problems.Count == 0)
            {
                if (attempt > 0)
                    logger.LogInformation(
                        "The {Provider} reply for {Feature} passed verification after {Fixes} fix turn(s).",
                        connection.Provider, call.Feature, attempt);

                return LlmResult<T>.Answered(value!);
            }

            if (attempt >= maxFixAttempts)
            {
                logger.LogWarning(
                    "The {Provider} reply for {Feature} failed verification ({Problems} problem(s)) after {Fixes} fix turn(s); "
                  + "treating it as a failed call.",
                    connection.Provider, call.Feature, problems.Count, attempt);

                throw new AiTutorServiceException(
                    $"The {connection.Provider} path returned an unusable reply for {call.Feature} "
                  + $"({problems.Count} verification problem(s)).");
            }

            attempt++;

            logger.LogInformation(
                "The {Provider} reply for {Feature} failed verification ({Problems} problem(s)); asking for a fix (turn {Turn}).",
                connection.Provider, call.Feature, problems.Count, attempt);

            current = WithFixTurn(call, reply.Text, problems);
        }
    }

    /// <summary>The parsed value and its problems; a parse failure is itself a problem.</summary>
    internal static (T? Value, IReadOnlyList<string> Problems) ParseAndVerify<T>(string? text, LlmVerifier<T>? verify)
        where T : class
    {
        if (string.IsNullOrWhiteSpace(text))
            return (null, ["The reply was empty. Reply with one JSON object that follows the schema."]);

        T? value;

        try
        {
            value = JsonSerializer.Deserialize<T>(StripFences(text), JsonOptions);
        }
        catch (JsonException)
        {
            return (null, ["The reply was not valid JSON for the required schema. Reply with exactly one JSON object and nothing else."]);
        }

        if (value is null)
            return (null, ["The reply was an empty JSON value. Reply with one JSON object that follows the schema."]);

        var problems = verify?.Invoke(value) ?? [];
        return (value, problems);
    }

    /// <summary>The original request, plus the previous reply and what was wrong with it.</summary>
    internal static LlmCall WithFixTurn(LlmCall call, string? previousReply, IReadOnlyList<string> problems)
    {
        var note = new StringBuilder();
        note.AppendLine("Your previous reply to this request could not be used, for these reasons:");

        foreach (var problem in problems.Take(20))
            note.Append("- ").AppendLine(problem);

        var echoed = previousReply ?? string.Empty;

        if (echoed.Length > MaxEchoedChars)
            echoed = echoed[..MaxEchoedChars];

        note.AppendLine();
        note.AppendLine("Your previous reply was:");
        note.AppendLine("<previous_reply>");
        note.AppendLine(echoed);
        note.AppendLine("</previous_reply>");
        note.AppendLine();
        note.Append("Reply again with a complete, corrected JSON object that fixes every problem above ")
            .Append("and still follows every earlier instruction. Do not mention this correction in the reply.");

        return call with
        {
            Feature = call.Feature,
            User = [.. call.User, LlmUserPart.Text(note.ToString())]
        };
    }

    /// <summary>
    /// A model asked for JSON sometimes wraps it in a ```json fence anyway (providers
    /// without strict structured output). The fence is not part of the answer.
    /// </summary>
    internal static string StripFences(string text)
    {
        var trimmed = text.Trim();

        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
            return trimmed;

        var firstNewline = trimmed.IndexOf('\n');
        var lastFence = trimmed.LastIndexOf("```", StringComparison.Ordinal);

        return firstNewline > 0 && lastFence > firstNewline
            ? trimmed[(firstNewline + 1)..lastFence].Trim()
            : trimmed;
    }
}
