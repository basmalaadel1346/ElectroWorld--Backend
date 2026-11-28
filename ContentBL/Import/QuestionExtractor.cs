using System.Text.RegularExpressions;

namespace ContentBL.Import;

/// <summary>
/// Pulls the questions already printed in a book out of its text, by fixed rules — no AI.
///
/// What it recognises:
/// * a numbered question — "3.", "3)", "Q3 -", "٣." — followed by lettered options
///   "a) … b) …" or "أ) … ب) …" (two to six of them): a multiple-choice question;
/// * a numbered statement marked "(T/F)", "True or False", "صح أم خطأ" or ending in "( )":
///   a true/false question;
/// * an answer key — a section headed "Answers", "Answer key", "الإجابات", "مفتاح الإجابة",
///   "الحلول" — with entries such as "1. b", "2) ج", "3- True", several to a line.
///
/// A numbered line with no options is NOT a question: it is a numbered list item, and
/// treating "1. Introduction" as a question with no answers would only make noise for the
/// admin to delete.
///
/// A question whose number appears in a key gets its answer from the key (source "Key");
/// the rest come out with no answer, and the admin sets it "next to the page" — a
/// multiple-choice question is never activated without exactly one correct answer.
/// </summary>
public static class QuestionExtractor
{
    private static readonly Regex QuestionStart = new(
        @"^\s*(?:Q(?:uestion)?\s*)?(?<n>\d{1,3}|[٠-٩]{1,3})\s*[\.\)\-–:]\s*(?<t>\S.*)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex Option = new(
        @"^\s*\(?(?<l>[a-fA-F]|[أابجدهو]|هـ)\s*[\.\)\-–:]\s*(?<t>\S.*)$",
        RegexOptions.Compiled);

    private static readonly Regex TrueFalseMarker = new(
        @"\((?:T\s*/\s*F|True\s*/\s*False|ص\s*/\s*خ)\)|\bTrue\s+or\s+False\b|صح\s+أم\s+خطأ|صح\s+او\s+خطأ|\(\s*\)\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex KeyHeading = new(
        @"^\s*(?:answers?(?:\s+key)?|answer\s+key|key\s+to\s+(?:exercises|questions)|الإجابات|الاجابات|مفتاح\s+الإجابة|مفتاح\s+الاجابة|الحلول|نموذج\s+الإجابة)\s*:?\s*$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private static readonly Regex KeyEntry = new(
        @"(?<!\d)(?<n>\d{1,3}|[٠-٩]{1,3})\s*[\.\)\-–:]\s*(?<a>[a-fA-F]|[أابجدهو]|هـ|true|false|صح|خطأ|خطا|T|F)(?![\p{L}\d])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static IReadOnlyList<ExtractedQuestion> Extract(IReadOnlyList<(int Page, string Text)> pages)
    {
        var questions = new List<Draft>();
        var key = new List<(string Number, string Answer, int Page)>();

        Draft? current = null;
        var inKey = false;

        void Finish()
        {
            if (current is not null && current.IsQuestion)
                questions.Add(current);

            current = null;
        }

        foreach (var (page, text) in pages)
        {
            foreach (var raw in (text ?? string.Empty).Split('\n'))
            {
                var line = raw.Trim();

                if (line.Length == 0)
                    continue;

                if (KeyHeading.IsMatch(line))
                {
                    Finish();
                    inKey = true;
                    continue;
                }

                if (inKey)
                {
                    var entries = KeyEntry.Matches(line);

                    if (entries.Count > 0)
                    {
                        foreach (Match entry in entries)
                            key.Add((Digits(entry.Groups["n"].Value), entry.Groups["a"].Value, page));

                        continue;
                    }

                    // A line that is not a key entry ends the key section.
                    inKey = false;
                }

                var option = Option.Match(line);

                if (current is not null && option.Success && current.CanTakeOption)
                {
                    current.Options.Add(Clip(option.Groups["t"].Value.Trim(), 500));
                    continue;
                }

                var start = QuestionStart.Match(line);

                if (start.Success)
                {
                    Finish();
                    current = new Draft(Digits(start.Groups["n"].Value), Clip(start.Groups["t"].Value.Trim(), 2000), page);
                    continue;
                }

                // A continuation line: more question text before the options start.
                if (current is not null && current.Options.Count == 0 && current.Text.Length < 1800)
                    current.Text = Clip($"{current.Text} {line}", 2000);
                else if (current is not null && current.Options.Count > 0)
                    Finish();
            }
        }

        Finish();

        return questions.Select(q => q.ToQuestion(key)).ToList();
    }

    /// <summary>Arabic-Indic digits to ASCII, so "٣" and "3" are the same question number.</summary>
    private static string Digits(string value) =>
        new(value.Select(c => c is >= '٠' and <= '٩' ? (char)('0' + (c - '٠')) : c).ToArray());

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    private sealed class Draft
    {
        public Draft(string number, string text, int page)
        {
            Number = number;
            Text = text;
            Page = page;
            IsTrueFalse = TrueFalseMarker.IsMatch(text);
        }

        public string Number { get; }

        public string Text { get; set; }

        public int Page { get; }

        public bool IsTrueFalse { get; }

        public List<string> Options { get; } = [];

        public bool CanTakeOption => !IsTrueFalse && Options.Count < 6;

        public bool IsQuestion => IsTrueFalse || Options.Count >= 2;

        public ExtractedQuestion ToQuestion(List<(string Number, string Answer, int Page)> key)
        {
            var arabic = Text.Any(c => c is >= '؀' and <= 'ۿ');

            var options = IsTrueFalse
                ? (IReadOnlyList<string>)(arabic ? ["صح", "خطأ"] : ["True", "False"])
                : Options;

            // The nearest key entry for this number at or after this question's page: a
            // book that restarts its numbering per chapter has one key per chapter, and the
            // first key after a question is the one that answers it.
            var answer = key
                .Where(k => k.Number == Number && k.Page >= Page)
                .OrderBy(k => k.Page)
                .Select(k => k.Answer)
                .FirstOrDefault();

            var correct = answer is null ? null : IndexOf(answer, IsTrueFalse, options.Count);

            var text = IsTrueFalse ? TrueFalseMarker.Replace(Text, string.Empty).Trim() : Text;

            return new ExtractedQuestion(
                Number, text, IsTrueFalse ? "TrueFalse" : "MultipleChoice", options, correct, Page);
        }

        private static int? IndexOf(string answer, bool trueFalse, int optionCount)
        {
            var a = answer.Trim().ToLowerInvariant();

            if (trueFalse)
                return a is "true" or "t" or "صح" ? 0 : a is "false" or "f" or "خطأ" or "خطا" ? 1 : null;

            var index = a switch
            {
                "a" or "أ" or "ا" => 0,
                "b" or "ب" => 1,
                "c" or "ج" => 2,
                "d" or "د" => 3,
                "e" or "هـ" or "ه" => 4,
                "f" or "و" => 5,
                _ => -1
            };

            return index >= 0 && index < optionCount ? index : null;
        }
    }
}

/// <param name="CorrectIndex">From the book's answer key, or null when it has none for this question.</param>
public sealed record ExtractedQuestion(
    string Number,
    string Text,
    string Kind,
    IReadOnlyList<string> Options,
    int? CorrectIndex,
    int Page);
