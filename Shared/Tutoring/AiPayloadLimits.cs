namespace Shared.Tutoring;

/// <summary>
/// Clamps every bounded field to the AI service's documented limits BEFORE the
/// request leaves us.
///
/// The service validates with Pydantic and answers 422 on anything out of range.
/// A 422 there is our bug — an eleventh item in a history list, a lesson title
/// two characters too long — but the child is the one who would see it as a
/// failed question. Trimming here turns a class of outages into a slightly
/// shorter prompt, which is always the better trade.
///
/// Truncation keeps the MOST USEFUL end of each field: history and mistake lists
/// keep their newest entries (the service itself only reads the last few), while
/// text keeps its beginning, where a title or a question says what it is about.
/// </summary>
public static class AiPayloadLimits
{
    /// <summary>
    /// The first <paramref name="maxLength"/> characters, trimmed, or an empty
    /// string. Never null, because most of these fields are non-nullable on the
    /// wire and the service treats empty as "not supplied".
    /// </summary>
    public static string Text(string? value, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var trimmed = value.Trim();

        return trimmed.Length <= maxLength ? trimmed : trimmed[..maxLength];
    }

    /// <summary>Like <see cref="Text"/>, but null stays null for an optional field.</summary>
    public static string? OptionalText(string? value, int maxLength)
    {
        var text = Text(value, maxLength);
        return text.Length == 0 ? null : text;
    }

    /// <summary>
    /// The LAST <paramref name="maxItems"/> non-blank entries, each trimmed to
    /// <paramref name="maxItemLength"/>. Newest-last is how the service reads
    /// history, so the tail is what must survive.
    /// </summary>
    public static IReadOnlyList<string> RecentItems(
        IEnumerable<string?>? values, int maxItems, int maxItemLength = 200)
    {
        if (values is null || maxItems <= 0)
            return [];

        var cleaned = values
            .Select(v => Text(v, maxItemLength))
            .Where(v => v.Length > 0)
            .ToList();

        return cleaned.Count <= maxItems
            ? cleaned
            : cleaned[^maxItems..];
    }

    /// <summary>
    /// The FIRST <paramref name="maxItems"/> non-blank entries. For lists the
    /// service reads from the front — knowledge gaps, components — where the
    /// caller has already put the most important item first.
    /// </summary>
    public static IReadOnlyList<string> LeadingItems(
        IEnumerable<string?>? values, int maxItems, int maxItemLength = 200)
    {
        if (values is null || maxItems <= 0)
            return [];

        return values
            .Select(v => Text(v, maxItemLength))
            .Where(v => v.Length > 0)
            .Take(maxItems)
            .ToList();
    }

    /// <summary>
    /// <paramref name="value"/> inside [min, max]. Used for the ranges the
    /// service enforces, above all <c>age</c> (6–14): a learner whose stored age
    /// is outside it — or unknown — must still be able to ask a question.
    /// </summary>
    public static int Clamp(int value, int min, int max) => Math.Clamp(value, min, max);

    /// <summary>The age the service will accept, from an age we may not know.</summary>
    public static int Age(int? age) => Clamp(age ?? DefaultAge, MinAge, MaxAge);

    public const int MinAge = 6;

    /// <summary>
    /// The FastAPI schema's documented ceiling (AI_INTEGRATION_CONTRACT.md, section 11),
    /// NOT the Child account type's: a Child account may be 15 (<c>Users:ChildMaxAge</c>),
    /// and a 15-year-old is sent to that service as 14 because anything higher is a 422.
    /// The direct path is not limited by it: it reads the real age from
    /// <c>AiAudienceHint.LearnerAge</c>, and its child profile is written for 6–15.
    /// Raise this only when the service's schema accepts more.
    /// </summary>
    public const int MaxAge = 14;

    /// <summary>
    /// Used when the learner's age is unknown. Mid-range on purpose: it is the
    /// least wrong single answer for a child whose age we were never told, and it
    /// is better than refusing to answer them.
    /// </summary>
    public const int DefaultAge = 10;

    /// <summary>1 or 2 — the only values the service accepts.</summary>
    public static int LearningLevel(int? level) => level == 2 ? 2 : 1;
}
