using Shared.Tutoring.Contracts;

namespace TutoringBL.Services;

/// <summary>
/// Everything the tutoring features say to a child, in both languages.
///
/// It is here rather than scattered through the services for two reasons. The AI
/// service's own fallback text is Arabic-or-English but its home-screen cards are
/// **hard-coded English with no language field at all** — unusable in an
/// Arabic-first app — so some of this replaces the service's words outright. And a
/// child who gets an error deserves a sentence, not a status code: every outcome
/// below has real text, so no branch in any service can end with nothing to show.
/// </summary>
public static class TutoringMessages
{
    private static bool En(string language) => language == AiTutorLanguages.English;

    /// <summary>The AI could not answer. Encourages a retry, because one usually works.</summary>
    public static string Unavailable(string language) => En(language)
        ? "I couldn't come up with an answer just now. Try asking me again in a moment!"
        : "مش قادر أجهّز لك إجابة في اللحظة دي. جرّب تسألني تاني بعد شوية!";

    /// <summary>The learner has spent their allowance. Names the wait, so it does not read as a wall.</summary>
    public static string QuotaExceeded(string language, int retryAfterSeconds)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(retryAfterSeconds / 60.0));

        if (retryAfterSeconds <= 90)
            return En(language)
                ? "You're asking faster than I can think! Give me a minute and try again."
                : "بتسأل أسرع مما أقدر أفكر! استنى دقيقة وجرّب تاني.";

        if (minutes < 60)
            return En(language)
                ? $"That's a lot of questions for now — try again in about {minutes} minutes."
                : $"دي أسئلة كتير في وقت قصير — جرّب تاني بعد حوالي {minutes} دقيقة.";

        return En(language)
            ? "You've used all your questions for today. Come back tomorrow — I'll be here!"
            : "خلّصت كل أسئلتك النهارده. تعالى بكرة، هكون في انتظارك!";
    }

    /// <summary>Too many safety refusals today. Says what happened without lecturing.</summary>
    public static string TooManyRefusals(string language) => En(language)
        ? "Let's take a break from questions for today and get back to the lessons."
        : "خلينا نسيب الأسئلة لبكرة ونرجع للدروس.";

    /// <summary>The feature is not configured in this deployment. Never blames the child.</summary>
    public static string NotConfigured(string language) => En(language)
        ? "The helper isn't available right now. Keep going with your lesson!"
        : "المساعد غير متاح حاليًا. كمّل في درسك!";

    /// <summary>No hints could be produced for a circuit attempt.</summary>
    public static string NoCircuitHints(string language) => En(language)
        ? "I couldn't work out a hint for this circuit. Check each connection one at a time!"
        : "مش قادر أطلع لك تلميح للدايرة دي. راجع كل وصلة لوحدها!";

    /// <summary>A dialogue ended because it hit our turn cap rather than the AI's suggestion.</summary>
    public static string ConversationTurnLimit(string language) => En(language)
        ? "That's a great session — you've worked through the whole thing. Well done!"
        : "جلسة ممتازة! خلّصنا الموضوع كله مع بعض. أحسنت!";

    // ---- Home cards. The service's own title/reason are English-only and
    // ---- hard-coded, so they are rebuilt here from its machine-readable decision.

    public static string ContinueTitle(string language, string? lessonTitle, string concept) =>
        !string.IsNullOrWhiteSpace(lessonTitle)
            ? lessonTitle!
            : En(language) ? $"Keep learning: {concept}" : $"واصل التعلّم: {concept}";

    public static string ContinueReason(string language, string? progressLabel) =>
        string.IsNullOrWhiteSpace(progressLabel)
            ? En(language)
                ? "Pick up the next activity in your path."
                : "كمّل النشاط التالي في مسارك."
            : En(language)
                ? $"Carry on from where you stopped: {progressLabel}."
                : $"كمّل من حيث توقفت: {progressLabel}.";

    public static string ReviewTitle(string language, string concept) => En(language)
        ? $"Review: {concept}"
        : $"مراجعة: {concept}";

    public static string ReviewReason(string language) => En(language)
        ? "Your recent answers show this one needs a bit more practice."
        : "إجاباتك الأخيرة بتقول إن الموضوع ده محتاج شغل شوية.";

    public static string MissionTitle(string language, string concept) => En(language)
        ? $"Today's mission: {concept}"
        : $"مهمة النهارده: {concept}";

    public static string LabMissionTitle(string language) => En(language)
        ? "Today's mission: back to the lab"
        : "مهمة النهارده: ارجع للمعمل";

    /// <summary>
    /// Names the fault the mission targets when it is known, in the catalogue's own
    /// child-readable words, so the card says what to practise and not only where.
    /// </summary>
    public static string LabMissionReason(string language, string? faultLabel = null) =>
        string.IsNullOrWhiteSpace(faultLabel)
            ? En(language)
                ? "Your last circuit didn't work yet — let's get it running."
                : "آخر دايرة عملتها لسه ما اشتغلتش — يلا نشغّلها."
            : En(language)
                ? $"Your circuit still has this problem: {faultLabel.Trim()}. Let's fix it."
                : $"دايرتك لسه فيها المشكلة دي: {faultLabel.Trim()}. يلا نصلّحها.";

    // ---- Circuit lab. Codes are identifiers, so they are listed as-is.

    /// <summary>Strict mode (<c>Tutoring:RejectUnknownCircuitCodes</c>) refused codes the catalogue does not know.</summary>
    public static string UnknownCircuitCodes(IReadOnlyList<string> codes) =>
        $"أكواد الأخطاء دي مش موجودة في الكتالوج: {string.Join("، ", codes)}. القائمة المتاحة في GET /api/tutoring/circuit-errors";

    /// <summary>Not one code of the request is known, so there is nothing safe to hint about.</summary>
    public static string NoKnownCircuitCodes(IReadOnlyList<string> codes) =>
        codes.Count == 0
            ? "ولا كود من أكواد الأخطاء دي معروف. القائمة المتاحة في GET /api/tutoring/circuit-errors"
            : $"ولا كود من أكواد الأخطاء دي معروف ({string.Join("، ", codes)}). القائمة المتاحة في GET /api/tutoring/circuit-errors";

    public static string MissionReason(string language, bool targetsGap, bool goalRemaining)
    {
        if (!goalRemaining)
            return En(language)
                ? "You've already hit today's goal — this one is just for fun."
                : "خلّصت هدف النهارده — دي للمتعة بس.";

        return targetsGap
            ? En(language)
                ? "This one targets something you've been missing."
                : "دي بتشتغل على حاجة كنت بتغلط فيها."
            : En(language)
                ? "A short challenge to finish today's goal."
                : "تحدي قصير يكمّل هدف النهارده.";
    }

    public static string GameReason(string language, bool targetsGap, string concept) => targetsGap
        ? En(language)
            ? $"A quick game to practise {concept}."
            : $"لعبة سريعة تتدرب بيها على {concept}."
        : En(language)
            ? $"A quick game to keep {concept} sharp."
            : $"لعبة سريعة تثبّت بيها {concept}.";

    /// <summary>
    /// The local game choice when a recent lab mistake picked it: names the fault in the
    /// catalogue's child-readable words, so the game is visibly about the circuit they
    /// could not get working.
    /// </summary>
    public static string LabGameReason(string language, string faultLabel) => En(language)
        ? $"A circuit game to fix what went wrong in your lab: {faultLabel.Trim()}."
        : $"لعبة دواير تصلّح بيها اللي حصل في المعمل: {faultLabel.Trim()}.";

    /// <summary>
    /// What a card says when the child has done nothing at all yet. Named rather
    /// than left to a concept string, because "electronics basics" as a heading on
    /// an empty home screen reads like a placeholder, which it would be.
    /// </summary>
    public static string StartingConcept(string language) => En(language)
        ? "Electronics basics"
        : "أساسيات الإلكترونيات";
}
