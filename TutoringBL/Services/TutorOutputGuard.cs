using System.Text;
using System.Text.RegularExpressions;

namespace TutoringBL.Services;

/// <summary>
/// Checks what the model wrote before a child sees it.
///
/// The AI service applies its own safety rules, and we still do this, because
/// "the upstream checks it" is not a control we own — and for three of the four
/// model-backed endpoints (circuit hints, project help, and whatever the games
/// endpoint really is) the guide is explicit that the internal safety flow was
/// never documented. A guard we can read beats a guarantee we were told about.
///
/// It is deliberately narrow. It is not a content classifier and does not try to
/// judge meaning; it removes the specific things that must never reach a child's
/// screen from a generative source:
///
/// * **Links and email addresses.** A model that emits a URL in a kids' app has
///   created an untrusted outbound click. There is no legitimate reason for one
///   here: every resource a child needs is inside the app.
/// * **Phone numbers.** Same reasoning, worse failure mode.
/// * **Control characters.** They are not content; they corrupt rendering and
///   invite terminal- and log-injection tricks.
///
/// Redaction rather than rejection, because a hint with one URL removed still
/// teaches, whereas a fallback teaches nothing. Only an answer that is empty or
/// absurdly long after cleaning is refused outright.
/// </summary>
public static partial class TutorOutputGuard
{
    /// <summary>
    /// A scheme-ful URL, a bare "www." host, or a bare domain with a common TLD.
    /// Deliberately broad: a false positive costs one redacted word in a sentence,
    /// a false negative costs a child an untrusted link.
    /// </summary>
    [GeneratedRegex(
        @"(?:[a-z][a-z0-9+.\-]*://\S+)|(?:\bwww\.\S+)|(?:\b[a-z0-9\-]+\.(?:com|net|org|io|ai|co|me|app|dev|xyz|ru|cn|info|biz)\b(?:/\S*)?)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 200)]
    private static partial Regex UrlPattern();

    [GeneratedRegex(
        @"\b[^\s@]+@[^\s@]+\.[^\s@]{2,}\b",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 200)]
    private static partial Regex EmailPattern();

    /// <summary>
    /// Seven or more digits, optionally grouped — long enough to be a phone number
    /// and short enough not to swallow the numbers electronics is made of. A
    /// resistance of 220, a 9V battery and 1000 ohms all stay intact.
    /// </summary>
    [GeneratedRegex(
        @"(?<![\d.])\+?[\d][\d\s\-().]{6,}[\d](?![\d.])",
        RegexOptions.CultureInvariant,
        matchTimeoutMilliseconds: 200)]
    private static partial Regex PhonePattern();

    private const string Redaction = "…";

    /// <summary>
    /// The cleaned text, or null when nothing usable is left. Null means "treat
    /// this as a failed call and show the fallback".
    /// </summary>
    /// <param name="text">What the model produced.</param>
    /// <param name="maxLength">Longest text the product will render.</param>
    /// <param name="redactions">How many things were removed — worth logging when above 0.</param>
    public static string? Clean(string? text, int maxLength, out int redactions)
    {
        redactions = 0;

        if (string.IsNullOrWhiteSpace(text))
            return null;

        // Length is checked BEFORE the regexes: running three patterns over a
        // runaway generation is the expensive way to discover it is too long.
        if (text.Length > maxLength)
            return null;

        var cleaned = StripControlCharacters(text);

        // ORDER MATTERS. Email before URL: the URL pattern matches a bare domain, so
        // running it first turns "helper@example.com" into "helper@…" — the local
        // part and the @ survive, which both leaks half an address and looks broken.
        // Redacting the whole address first leaves nothing for the URL pattern to
        // find.
        cleaned = Redact(cleaned, EmailPattern(), ref redactions);
        cleaned = Redact(cleaned, UrlPattern(), ref redactions);
        cleaned = Redact(cleaned, PhonePattern(), ref redactions);

        cleaned = CollapseWhitespace(cleaned);

        return cleaned.Length == 0 ? null : cleaned;
    }

    /// <summary>Same rules, for a list of hints. Unusable entries are dropped, not blanked.</summary>
    public static List<string> CleanAll(
        IEnumerable<string>? texts, int maxLength, out int redactions)
    {
        redactions = 0;
        var kept = new List<string>();

        if (texts is null)
            return kept;

        foreach (var text in texts)
        {
            var cleaned = Clean(text, maxLength, out var itemRedactions);
            redactions += itemRedactions;

            if (cleaned is not null)
                kept.Add(cleaned);
        }

        return kept;
    }

    private static string Redact(string text, Regex pattern, ref int redactions)
    {
        try
        {
            var count = 0;

            var result = pattern.Replace(text, _ =>
            {
                count++;
                return Redaction;
            });

            redactions += count;
            return result;
        }
        catch (RegexMatchTimeoutException)
        {
            // A pathological input beat the 200 ms budget. Refusing the text is the
            // safe answer: we cannot say it is clean, so we do not claim it is.
            redactions++;
            return string.Empty;
        }
    }

    /// <summary>
    /// Drops every control character except the newline and tab a paragraph
    /// legitimately contains. \r is dropped rather than kept so line endings are
    /// uniform whatever the model emitted.
    /// </summary>
    private static string StripControlCharacters(string text)
    {
        var builder = new StringBuilder(text.Length);

        foreach (var ch in text)
        {
            if (ch is '\n' or '\t')
            {
                builder.Append(ch);
                continue;
            }

            if (char.IsControl(ch))
                continue;

            builder.Append(ch);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Runs of blank space become one space, and runs of blank lines become one
    /// blank line — so a redacted sentence does not leave a gap where the URL was.
    /// </summary>
    private static string CollapseWhitespace(string text)
    {
        var builder = new StringBuilder(text.Length);
        var newlines = 0;
        var pendingSpace = false;

        foreach (var ch in text)
        {
            if (ch == '\n')
            {
                newlines++;
                pendingSpace = false;
                continue;
            }

            if (char.IsWhiteSpace(ch))
            {
                pendingSpace = true;
                continue;
            }

            if (builder.Length > 0)
            {
                if (newlines > 0)
                    builder.Append(newlines >= 2 ? "\n\n" : "\n");
                else if (pendingSpace)
                    builder.Append(' ');
            }

            newlines = 0;
            pendingSpace = false;
            builder.Append(ch);
        }

        return builder.ToString().Trim();
    }
}
