using System.Text.Json.Serialization;

namespace Shared.Tutoring.Contracts;

/// <summary>
/// Who we are talking to. A ten-year-old learning what a resistor does and a
/// second-year undergraduate revising Control 1 need different vocabulary,
/// different worked examples and different refusals — so the audience is a
/// first-class input to the prompt, not something the model is left to infer from
/// an age field.
/// </summary>
public static class AiAudiences
{
    /// <summary>6–15 (the Child account type), the kids' curriculum. Arabic-first, playful, no algebra.</summary>
    public const string Child = "child";

    /// <summary>A university subject (Electronics 1, Control 2, …). Rigorous, symbolic, exam-shaped.</summary>
    public const string UniversityStudent = "university_student";

    public static readonly IReadOnlyList<string> All = [Child, UniversityStudent];

    /// <summary>
    /// The canonical spelling whatever the casing, defaulting to
    /// <see cref="Child"/>. Child is the safe default: its rules are the stricter
    /// pair, so an unknown audience is served the more careful prompt rather than
    /// the more permissive one.
    /// </summary>
    public static string Normalize(string? audience) =>
        All.FirstOrDefault(a => string.Equals(a, audience?.Trim(), StringComparison.OrdinalIgnoreCase))
        ?? Child;

    /// <summary>Maps <c>Shared.Content.LearnerTypeNames</c> onto an audience.</summary>
    public static string FromLearnerType(string? learnerType) =>
        string.Equals(learnerType?.Trim(), "UniversityStudent", StringComparison.OrdinalIgnoreCase)
            ? UniversityStudent
            : Child;
}

/// <summary>
/// Which of the three parallel presentations of a university chapter the learner
/// is working from. A chapter studied from the lecture slides and the same chapter
/// read in the textbook are the same material said differently — and the tutor's
/// examples should match the one in front of them.
/// </summary>
public static class AiChapterSources
{
    public const string Book = "book";
    public const string Section = "section";
    public const string Lecture = "lecture";

    /// <summary>The spec's name for the lecture material; "lecture" is read as this.</summary>
    public const string Slides = "slides";

    public static readonly IReadOnlyList<string> All = [Book, Section, Slides];

    /// <summary>The canonical spelling, or null when it is not one of the three. "lecture" → slides.</summary>
    public static string? Normalize(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
            return null;

        if (string.Equals(source.Trim(), Lecture, StringComparison.OrdinalIgnoreCase))
            return Slides;

        return All.FirstOrDefault(s => string.Equals(s, source.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>
/// The audience facts the DIRECT Claude path uses to build its system prompt.
///
/// ⚠️ <b>Never serialized.</b> Every property is <see cref="JsonIgnoreAttribute"/>d
/// because the external FastAPI service's schemas do not have these fields, and
/// sending an unknown field to a strict schema is a 422 that would surface to a
/// learner as a failed question. This object exists inside our process only: the
/// FastAPI client ignores it, the direct client reads it.
///
/// It is also why the direct path is the one that genuinely serves university
/// students. The external service's <c>age</c> is capped at 6–14 by its own
/// schema, so a 20-year-old's real age can only travel this way.
///
/// Like everything else about a learner, it is assembled server-side from the
/// token's user. A client may not fill it.
/// </summary>
public sealed class AiAudienceHint
{
    /// <summary>See <see cref="AiAudiences"/>.</summary>
    [JsonIgnore]
    public string Audience { get; init; } = AiAudiences.Child;

    /// <summary>
    /// The learner's real age, unclamped — 20 for an undergraduate, where the
    /// wire's <c>age</c> field had to be squeezed into 6–14. Null when unknown.
    /// </summary>
    [JsonIgnore]
    public int? LearnerAge { get; init; }

    /// <summary>The track's stable machine name, e.g. <c>circuits-1</c>. Null before they choose one.</summary>
    [JsonIgnore]
    public string? TrackCode { get; init; }

    /// <summary>The track's display title, e.g. "Circuits 1".</summary>
    [JsonIgnore]
    public string? TrackTitle { get; init; }

    /// <summary>
    /// The chapter (a level, for a university track) they are on, by title.
    /// </summary>
    [JsonIgnore]
    public string? ChapterTitle { get; init; }

    /// <summary>See <see cref="AiChapterSources"/>. Null for a child, or when unknown.</summary>
    [JsonIgnore]
    public string? ChapterSource { get; init; }

    /// <summary>The audience hint for a learner we know nothing about yet.</summary>
    public static AiAudienceHint ForChild { get; } = new() { Audience = AiAudiences.Child };

    /// <summary>True for the university audience — the one that gets the rigorous prompt.</summary>
    [JsonIgnore]
    public bool IsUniversity => AiAudiences.Normalize(Audience) == AiAudiences.UniversityStudent;
}
