using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Tutoring.Contracts;

namespace AIIntegration.Prompts;

/// <summary>
/// The per-audience teaching data the prompt is allowed to load from disk: which
/// subjects exist, what each one's chapters are called, the relations that carry
/// most of the marks, and the mistakes that cost them.
///
/// <b>Why this is data and the guardrails are not.</b> A syllabus changes every
/// term and belongs to whoever teaches the course; a safety rule does not change
/// and belongs to the code. Splitting them that way means a wrong file here makes
/// the tutor vaguer, never unsafe — the worst case is that it stops knowing the
/// chapter is called "Second-order transients" and calls it "this topic".
///
/// Missing, empty or malformed files are therefore not an error. They are logged
/// once and the prompt is built without this block.
/// </summary>
public sealed class CurriculumKnowledge
{
    /// <summary>child | university_student. See <see cref="AiAudiences"/>.</summary>
    [JsonPropertyName("audience")]
    public string Audience { get; init; } = AiAudiences.Child;

    /// <summary>
    /// Free text appended verbatim to the prompt for this audience — house style,
    /// naming conventions, a note about the local marking scheme. Trimmed to
    /// <see cref="MaxNotesLength"/>.
    /// </summary>
    [JsonPropertyName("notes")]
    public string? Notes { get; init; }

    [JsonPropertyName("subjects")]
    public IReadOnlyList<CurriculumSubject> Subjects { get; init; } = [];

    /// <summary>Terms to prefer, for this audience, across every subject.</summary>
    [JsonPropertyName("preferred_terms")]
    public IReadOnlyList<string> PreferredTerms { get; init; } = [];

    /// <summary>Terms to avoid for this audience — too advanced, or locally ambiguous.</summary>
    [JsonPropertyName("avoid_terms")]
    public IReadOnlyList<string> AvoidTerms { get; init; } = [];

    public const int MaxNotesLength = 2_000;

    /// <summary>The empty pack, used whenever a file is absent or unusable.</summary>
    public static CurriculumKnowledge Empty { get; } = new();

    /// <summary>
    /// The subject matching a track code, or null. Matched case-insensitively on
    /// the code, because the code is the thing both sides actually agree on — a
    /// title gets re-worded, <c>circuits-1</c> does not.
    /// </summary>
    public CurriculumSubject? FindSubject(string? trackCode) =>
        string.IsNullOrWhiteSpace(trackCode)
            ? null
            : Subjects.FirstOrDefault(s =>
                string.Equals(s.Code?.Trim(), trackCode.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>One subject — a child "world" or a university course.</summary>
public sealed class CurriculumSubject
{
    /// <summary>Must match a <c>LearningContent.Tracks.Code</c>, e.g. <c>control-1</c>.</summary>
    [JsonPropertyName("code")]
    public string Code { get; init; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; init; } = string.Empty;

    /// <summary>The Arabic title, when the course is known by one.</summary>
    [JsonPropertyName("title_ar")]
    public string? TitleAr { get; init; }

    /// <summary>
    /// Chapter titles in teaching order. For a university track a chapter IS a
    /// level, so this list is also what the three sources (book, section, lecture)
    /// are three views of.
    /// </summary>
    [JsonPropertyName("chapters")]
    public IReadOnlyList<string> Chapters { get; init; } = [];

    /// <summary>
    /// The handful of relations that carry the subject, written the way the answer
    /// should write them. Sent so the tutor uses the course's notation rather than
    /// its own.
    /// </summary>
    [JsonPropertyName("key_relations")]
    public IReadOnlyList<string> KeyRelations { get; init; } = [];

    /// <summary>
    /// What learners reliably get wrong here. The single most useful thing in this
    /// file: it turns a generic explanation into one aimed at the actual error.
    /// </summary>
    [JsonPropertyName("common_mistakes")]
    public IReadOnlyList<string> CommonMistakes { get; init; } = [];
}

/// <summary>Reads the per-audience packs. One implementation, cached for the process lifetime.</summary>
public interface ICurriculumKnowledgeProvider
{
    /// <summary>The pack for an audience, or <see cref="CurriculumKnowledge.Empty"/>. Never throws.</summary>
    CurriculumKnowledge Get(string audience);
}

/// <summary>
/// Loads <c>{PromptDataPath}/child.json</c> and
/// <c>{PromptDataPath}/university.json</c> once, on first use.
///
/// Registered as a singleton and lazily initialised rather than loaded at startup:
/// a deployment with no packs should boot and serve, and discovering that at the
/// first tutoring call costs one log line instead of a failed start-up.
/// </summary>
public sealed class FileCurriculumKnowledgeProvider : ICurriculumKnowledgeProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly AiSettings _settings;
    private readonly ILogger<FileCurriculumKnowledgeProvider> _logger;
    private readonly Lazy<IReadOnlyDictionary<string, CurriculumKnowledge>> _packs;

    public FileCurriculumKnowledgeProvider(
        IOptions<AiSettings> options,
        ILogger<FileCurriculumKnowledgeProvider> logger)
    {
        _settings = options.Value;
        _logger = logger;
        _packs = new Lazy<IReadOnlyDictionary<string, CurriculumKnowledge>>(
            LoadAll, LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public CurriculumKnowledge Get(string audience)
    {
        var key = AiAudiences.Normalize(audience);
        return _packs.Value.TryGetValue(key, out var pack) ? pack : CurriculumKnowledge.Empty;
    }

    private IReadOnlyDictionary<string, CurriculumKnowledge> LoadAll()
    {
        var packs = new Dictionary<string, CurriculumKnowledge>(StringComparer.OrdinalIgnoreCase)
        {
            [AiAudiences.Child] = Load("child.json", AiAudiences.Child),
            [AiAudiences.UniversityStudent] = Load("university.json", AiAudiences.UniversityStudent)
        };

        return packs;
    }

    private CurriculumKnowledge Load(string fileName, string audience)
    {
        var path = Resolve(fileName);

        if (path is null)
        {
            // Not a warning. An installation that has not written its syllabus yet is
            // a normal installation; the tutor simply speaks in general terms.
            _logger.LogInformation(
                "No prompt-data pack for the {Audience} audience ({FileName} was not found under {Folder}); "
              + "the tutor will run without curriculum hints.",
                audience, fileName, _settings.PromptDataPath);

            return CurriculumKnowledge.Empty;
        }

        try
        {
            var pack = JsonSerializer.Deserialize<CurriculumKnowledge>(File.ReadAllText(path), JsonOptions);

            if (pack is null)
            {
                _logger.LogWarning("The prompt-data pack {FileName} deserialized to null; ignoring it.", fileName);
                return CurriculumKnowledge.Empty;
            }

            _logger.LogInformation(
                "Loaded the {Audience} prompt-data pack: {SubjectCount} subject(s).",
                audience, pack.Subjects.Count);

            return pack;
        }
        catch (Exception ex)
        {
            // Malformed data must not take the tutor down with it — and must not be
            // retried on every request either, which is what Lazy already guarantees.
            _logger.LogError(ex,
                "The prompt-data pack {FileName} could not be read; the tutor will run without "
              + "curriculum hints for the {Audience} audience.", fileName, audience);

            return CurriculumKnowledge.Empty;
        }
    }

    /// <summary>
    /// The first readable candidate, or null. The output directory is tried before
    /// the working directory because that is where a published app's content files
    /// land; the working directory is what makes <c>dotnet run</c> from the repo work.
    /// </summary>
    private string? Resolve(string fileName)
    {
        var folder = _settings.PromptDataPath;

        if (string.IsNullOrWhiteSpace(folder))
            return null;

        IEnumerable<string> candidates = Path.IsPathRooted(folder)
            ? [Path.Combine(folder, fileName)]
            :
            [
                Path.Combine(AppContext.BaseDirectory, folder, fileName),
                Path.Combine(Directory.GetCurrentDirectory(), folder, fileName)
            ];

        foreach (var candidate in candidates)
        {
            try
            {
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "A prompt-data path could not be probed; trying the next one.");
            }
        }

        return null;
    }
}
