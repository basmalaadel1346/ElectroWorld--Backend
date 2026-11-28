using System.Globalization;
using System.Text;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;

namespace AIIntegration.Prompts;

/// <summary>
/// Builds the system prompt and the user turn for every direct Claude call.
///
/// <b>This class is the whole of "the .NET side owns the prompt".</b> The
/// external FastAPI service builds its own prompts and we cannot see them; on the
/// direct path there is no service, so the rules, the persona, the scope and the
/// output contract are all assembled here from types we control. That is the
/// point of having the direct path at all: the guardrails become reviewable, and
/// they become the same guardrails on every deployment.
///
/// It is deliberately pure — no HTTP, no I/O beyond the curriculum provider's
/// cached read, no clock, no randomness. Given the same request it returns the
/// same three strings, which is what makes it testable and what makes the cached
/// preamble stable enough to actually hit the cache.
/// </summary>
public interface ITutorPromptBuilder
{
    TutorPrompt ForTutor(AiTutorRequest request);

    TutorPrompt ForConversation(AiConversationRequest request, int maxTurns);

    TutorPrompt ForCircuitHints(AiCircuitHintRequest request, AiAudienceHint? audience);

    TutorPrompt ForProjectHelp(AiProjectHelpRequest request);

    TutorPrompt ForGameRecommendation(AiLearningContext context, IReadOnlyList<string> gameTypes);
}

/// <inheritdoc />
public sealed class TutorPromptBuilder : ITutorPromptBuilder
{
    private readonly ICurriculumKnowledgeProvider _curriculum;

    public TutorPromptBuilder(ICurriculumKnowledgeProvider curriculum) => _curriculum = curriculum;

    // ---------------------------------------------------------------- tutor

    public TutorPrompt ForTutor(AiTutorRequest request)
    {
        const string task = """
            YOUR TASK:
            Answer the learner's question about electronics, using the lesson material below
            when it is relevant and your own knowledge when it is not.

            - If a lesson is named, connect the answer to it explicitly — that is the whole
              value of answering inside a lesson rather than in a search box.
            - If the question is a bare follow-up ("again?", "why?", "I don't understand")
              and a topic in progress is given, continue that topic.
            - If you must decline on safety or scope grounds, put the decline in the answer
              field, set confidence to 1, and leave fallback_required false: a refusal is a
              real answer, not a failure.
            """;

        var preamble = Preamble(request.Audience, task, request.Language);
        var context = LearnerBlock(request).ToString();

        var user = new StringBuilder()
            .AppendLine("The learner asks:")
            .AppendLine(TutorGuardrails.Fence(request.Question))
            .ToString();

        return new TutorPrompt(preamble, context, user);
    }

    // --------------------------------------------------------- conversation

    public TutorPrompt ForConversation(AiConversationRequest request, int maxTurns)
    {
        var task = $"""
            YOUR TASK:
            You are running a short back-and-forth: you ask, the learner answers, you judge
            the answer and decide what to do next. Judge ONLY the answer they just gave.

            answer_evaluation — pick exactly one:
            - correct            they showed the idea, even if the wording is clumsy
            - partially_correct  one real piece right, one piece missing or wrong
            - incorrect          the idea is wrong, however confidently it is stated
            - unclear            you genuinely cannot tell what they mean
            - off_topic          an answer about something else
            - not_answered       empty, or "I don't know" with nothing attempted

            next_action — pick exactly one:
            - ask_question  they have this point; move to the next one
            - follow_up     they are close; ask about the part they left out
            - retry         wrong, but one nudge would fix it; ask the same thing differently
            - finish        they understand it, or this is the last turn
            - redirect      off scope; name what you are studying and ask about that instead

            Rules that decide the rest:
            - concept_understood is true ONLY when they have DEMONSTRATED the idea in their
              own words. Agreeing with you, repeating you, or saying "yes" is not
              demonstrating it.
            - next_question must be null when next_action is finish, and a real question
              otherwise. Never ask two things in one question.
            - This is turn {request.Turn.ToString(CultureInfo.InvariantCulture)} of at most
              {maxTurns.ToString(CultureInfo.InvariantCulture)}. On the last turn you must
              finish: close warmly, say the one thing worth remembering, and stop. Never
              leave a learner mid-thread.
            - Never repeat a question they have already answered correctly.
            - feedback comes first and is what they read: tell them what was right before
              what was missing, always in that order.
            """;

        var preamble = Preamble(request.Audience, task, request.Language);

        var context = new StringBuilder();
        AppendAudienceFacts(context, request.Audience, request.Age, request.LearningLevel);
        AppendLine(context, "Lesson", request.CurrentLesson);
        AppendLine(context, "Topic in progress", request.CurrentTopic);
        AppendLine(context, "Learning objective", request.LearningObjective);
        AppendList(context, "Lessons already finished", request.LessonHistory);
        AppendList(context, "Topics they keep getting wrong", request.PreviousMistakes);

        var user = new StringBuilder();

        if (string.IsNullOrWhiteSpace(request.AiQuestion))
        {
            user.AppendLine(
                "This is the first turn: nothing has been asked yet. Open the thread with one "
              + "question that checks whether they already know the topic above. Set "
              + "answer_evaluation to not_answered and next_action to ask_question.");
        }
        else
        {
            user.AppendLine("You asked:").AppendLine(request.AiQuestion).AppendLine();

            if (!string.IsNullOrWhiteSpace(request.PreviousFeedback))
                user.AppendLine("Your previous feedback was:").AppendLine(request.PreviousFeedback).AppendLine();

            user.AppendLine("They answered:").AppendLine(TutorGuardrails.Fence(request.ChildAnswer));
        }

        return new TutorPrompt(preamble, context.ToString(), user.ToString());
    }

    // ------------------------------------------------------- circuit hints

    public TutorPrompt ForCircuitHints(AiCircuitHintRequest request, AiAudienceHint? audience)
    {
        const string task = """
            YOUR TASK:
            A learner's circuit did not work and the simulator reported the errors below.
            Give 1 to 3 hints, most useful first.

            - A hint points at where to look. It does not give the fix. "Follow the wire
              from the battery's minus back to the lamp — does it get there?" is a hint;
              "connect pin 3 to ground" is the answer, and hands them nothing.
            - One hint per error at most, and skip errors that are consequences of another
              one: three hints about the same missing wire read as three problems.
            - Each hint is one sentence.
            - The error codes are ours, not theirs. Never quote a code, a field name or any
              other internal identifier back to a learner; say what it means.
            - If the errors do not tell you enough to hint at anything real, return a single
              hint telling them to check the connection order from the power source, and set
              confidence low. Do not invent a fault.
            - Lead with High-severity faults: in a real circuit they damage a part, so they
              matter before anything else does.
            - When a fault is listed under "faults they have hit before and fixed since", it
              keeps coming back. Say so kindly in that hint ("this one has caught you before —
              …") and point at the habit that prevents it, not only this instance.
            - When a fault is listed under "faults still unresolved from an earlier attempt",
              the hint they got last time did not get them past it. Do not repeat the obvious
              explanation: come at it from a different angle, more concretely, with one small
              first step to check. Never say "as I told you" or make them feel slow.
            """;

        // The circuit endpoint's schema carries no language field, so hints follow the
        // app's default. Arabic-first is the product decision, not a per-call one.
        var preamble = Preamble(audience, task, AiTutorLanguages.Arabic);

        // Two different histories, kept apart: a fault that keeps coming BACK after being
        // fixed is a habit to name, one that was never fixed means the last hint missed.
        // Every field read here is on the FastAPI wire too (PromptWireParityTests).
        var unresolved = (request.UnresolvedCodes ?? []).ToList();
        var recurring = (request.PreviouslySeenCodes ?? [])
            .Where(c => !unresolved.Contains(c, StringComparer.Ordinal))
            .ToList();

        var context = new StringBuilder();
        AppendAudienceFacts(context, audience, age: null, learningLevel: null);
        AppendLine(context, "What they were building", request.Concept);
        AppendList(context, "Faults they have hit before and fixed since", recurring);
        AppendList(context, "Faults still unresolved from an earlier attempt", unresolved);

        var user = new StringBuilder().AppendLine("The simulator reported:");

        if (request.Errors.Count == 0)
        {
            user.AppendLine("- (no specific errors were reported)");
        }
        else
        {
            foreach (var error in request.Errors)
            {
                var message = string.IsNullOrWhiteSpace(error.Message) ? "(no detail)" : error.Message;
                user.Append("- ").Append(error.Code);

                var facts = new[]
                    {
                        string.IsNullOrWhiteSpace(error.Severity) ? null : $"severity {error.Severity.Trim()}",
                        string.IsNullOrWhiteSpace(error.Concept) ? null : $"concept: {error.Concept.Trim()}"
                    }
                    .Where(f => f is not null)
                    .ToList();

                if (facts.Count > 0)
                    user.Append(" (").Append(string.Join("; ", facts)).Append(')');

                user.Append(": ").AppendLine(message);
            }
        }

        return new TutorPrompt(preamble, context.ToString(), user.ToString());
    }

    // -------------------------------------------------------- project help

    public TutorPrompt ForProjectHelp(AiProjectHelpRequest request)
    {
        const string task = """
            YOUR TASK:
            Help with the hands-on project described below. They are holding real
            components, so this is the answer where safety matters most.

            - Answer the step they are on. Do not re-plan their project and do not list
              every remaining step.
            - Work with the components they actually have. If the project needs one they
              have not listed, say which and why, and give the nearest thing that would work
              if there is one.
            - If they have tried something already, say why it did not work before saying
              what to try instead. Otherwise they will try it again.
            - Anything mains-powered, anything over 24 V, and anything involving a hot
              soldering iron without an adult present: decline the specific step, say what
              part is unsafe, and give the safe version. Confidence 1.
            """;

        var preamble = Preamble(request.Audience, task, request.Language);

        var context = new StringBuilder();
        AppendAudienceFacts(context, request.Audience, request.Age, request.LearningLevel);
        AppendLine(context, "Project goal", request.ProjectGoal);
        AppendLine(context, "Step they are on", request.CurrentStep);
        AppendLine(context, "Project notes", request.ProjectContext);
        AppendList(context, "Components they have", request.Components);
        AppendList(context, "What they have already tried", request.PreviousAttempts);
        AppendList(context, "Lessons already finished", request.LessonHistory);
        AppendList(context, "Topics they keep getting wrong", request.PreviousMistakes);

        var user = new StringBuilder()
            .AppendLine("The learner asks:")
            .AppendLine(TutorGuardrails.Fence(request.Question))
            .ToString();

        return new TutorPrompt(preamble, context.ToString(), user);
    }

    // -------------------------------------------------- game recommendation

    public TutorPrompt ForGameRecommendation(AiLearningContext context, IReadOnlyList<string> gameTypes)
    {
        var task = $"""
            YOUR TASK:
            Choose the one game to offer this learner next, and the one concept it should
            drill.

            game_type must be exactly one of: {string.Join(", ", gameTypes)}.

            - Pick the concept from their knowledge gaps first, then from the lesson they
              are on. Never pick something they have not met yet.
            - Match the game to the gap, not to variety: a mistake about which component is
              which wants matching or memory; a mistake about order or polarity wants sort;
              a wrong circuit wants find_mistake or circuit_builder; a naming gap wants
              component_catch or drag_drop.
            - Do not repeat the game they played most recently (the first one listed) unless
              the gap plainly calls for it.
            - A concept they practised very recently needs a game more than more practice.
            - reason is one short sentence, addressed to the learner, and must not mention
              gaps, weaknesses, scores or mistakes. "Let's get quick at spotting resistors"
              — never "you keep getting resistors wrong".
            - next_action is play_game, or practice when the concept needs explaining before
              a game would help.
            - A circuit fault that is still unresolved, or that keeps happening, is a gap too:
              find_mistake or circuit_builder on its concept can be the right choice.
            """;

        var preamble = Preamble(context.Audience, task, AiTutorLanguages.Arabic);

        var facts = new StringBuilder();
        AppendAudienceFacts(facts, context.Audience, context.Age, context.LearningLevel);
        AppendLine(facts, "Lesson they are on", context.CurrentLesson);
        AppendLine(facts, "Lesson progress", context.LessonProgress);
        AppendList(facts, "Knowledge gaps, weakest first", context.KnowledgeGaps);
        AppendList(facts, "Topics they keep getting wrong", context.PreviousMistakes);
        AppendList(facts, "Games played recently, newest first", context.GameHistory);
        AppendList(facts, "Concepts practised recently", context.PracticeHistory);
        AppendLabErrors(facts, context);
        AppendList(facts, "Lessons already finished", context.LessonHistory);

        var user = "Choose the next game for this learner.";

        return new TutorPrompt(preamble, facts.ToString(), user);
    }

    // ------------------------------------------------------------ assembly

    /// <summary>
    /// The stable half: universal guardrails, then the audience profile, then this
    /// feature's task rules, then the curriculum block, then the answer language.
    ///
    /// Order is not cosmetic. Guardrails first means they are never read as
    /// qualifications of a later instruction, and the task rules sit after the
    /// audience profile so "answer in 2–5 sentences" is already in force when the
    /// task says what to answer.
    /// </summary>
    private string Preamble(AiAudienceHint? audience, string task, string language)
    {
        var profile = AudiencePromptProfile.For(audience);

        var builder = new StringBuilder()
            .AppendLine(TutorGuardrails.Core)
            .AppendLine()
            .AppendLine(profile.Render())
            .AppendLine()
            .AppendLine(task);

        var curriculum = CurriculumBlock(audience, profile.Audience);

        if (curriculum is not null)
            builder.AppendLine().AppendLine(curriculum);

        builder.AppendLine().AppendLine(LanguageRule(language));

        return builder.ToString();
    }

    /// <summary>
    /// The learner's subject, its chapters, its notation and its usual mistakes —
    /// for THEIR subject only.
    ///
    /// Only theirs, because sending all eight courses would spend most of the
    /// prompt describing material the learner is not studying, and a model handed
    /// eight syllabi answers from the wrong one often enough to matter.
    /// </summary>
    private string? CurriculumBlock(AiAudienceHint? audience, string audienceName)
    {
        var pack = _curriculum.Get(audienceName);
        var subject = pack.FindSubject(audience?.TrackCode);

        var builder = new StringBuilder();

        if (subject is not null)
        {
            builder.AppendLine("THEIR COURSE:");
            builder.Append("- Subject: ").Append(subject.Title);

            if (!string.IsNullOrWhiteSpace(subject.TitleAr))
                builder.Append(" (").Append(subject.TitleAr).Append(')');

            builder.AppendLine();

            AppendList(builder, "- Chapters, in teaching order", subject.Chapters, limit: 30);
            AppendList(builder, "- Notation and relations to use", subject.KeyRelations, limit: 20);
            AppendList(builder, "- What learners usually get wrong here", subject.CommonMistakes, limit: 20);
        }

        AppendList(builder, "Prefer these terms", pack.PreferredTerms, limit: 40);
        AppendList(builder, "Avoid these terms", pack.AvoidTerms, limit: 40);

        if (!string.IsNullOrWhiteSpace(pack.Notes))
        {
            builder.AppendLine("House notes:");
            builder.AppendLine(AiPayloadLimits.Text(pack.Notes, CurriculumKnowledge.MaxNotesLength));
        }

        return builder.Length == 0 ? null : builder.ToString().TrimEnd();
    }

    private static string LanguageRule(string language) =>
        AiTutorLanguages.Normalize(language) == AiTutorLanguages.English
            ? "LANGUAGE: Answer in English."
            : "LANGUAGE: Answer in Arabic. Every sentence the learner reads is Arabic, even when "
            + "a technical term stays in English inside brackets.";

    /// <summary>
    /// Who they are, at the top of the volatile block. The real age goes here when
    /// we have it: the external service's schema caps age at 14, so this is the
    /// only place a twenty-year-old's actual age can be stated.
    /// </summary>
    private static void AppendAudienceFacts(
        StringBuilder builder, AiAudienceHint? audience, int? age, int? learningLevel)
    {
        builder.AppendLine("THIS LEARNER:");

        var realAge = audience?.LearnerAge ?? age;

        if (realAge is int years)
            builder.Append("- Age: ").Append(years.ToString(CultureInfo.InvariantCulture)).AppendLine();

        if (learningLevel is int level)
            builder.Append("- Stage: ")
                   .AppendLine(level >= 2 ? "past the basics" : "beginner");

        if (audience is not null)
        {
            if (!string.IsNullOrWhiteSpace(audience.TrackTitle))
                builder.Append("- Studying: ").AppendLine(audience.TrackTitle);

            if (!string.IsNullOrWhiteSpace(audience.ChapterTitle))
                builder.Append("- Chapter: ").AppendLine(audience.ChapterTitle);

            // The three sources are three presentations of one chapter. Saying which one
            // they are reading is what lets the examples match the page in front of them.
            if (AiChapterSources.Normalize(audience.ChapterSource) is string source)
                builder.Append("- Working from: ").AppendLine(source switch
                {
                    AiChapterSources.Book => "the textbook",
                    AiChapterSources.Section => "the tutorial/section sheet",
                    AiChapterSources.Slides => "the lecture slides",
                    _ => source
                });
        }
    }

    /// <summary>
    /// The learner's recent circuit faults, most relevant first, with what makes each one
    /// matter. Falls back to the bare codes when the details are absent (an older caller).
    /// </summary>
    private static void AppendLabErrors(StringBuilder builder, AiLearningContext context)
    {
        var details = (context.LabErrorDetails ?? [])
            .Where(d => !string.IsNullOrWhiteSpace(d.Code))
            .Take(10)
            .ToList();

        if (details.Count == 0)
        {
            AppendList(builder, "Circuit faults they hit recently", context.LabErrors);
            return;
        }

        var items = details.Select(d =>
        {
            var parts = new List<string>();

            if (!string.IsNullOrWhiteSpace(d.Concept))
                parts.Add(d.Concept.Trim());

            if (!string.IsNullOrWhiteSpace(d.Severity))
                parts.Add($"severity {d.Severity.Trim()}");

            parts.Add(d.Occurrences == 1 ? "once" : $"{d.Occurrences.ToString(CultureInfo.InvariantCulture)} times");
            parts.Add($"last {d.HoursSinceLastSeen.ToString(CultureInfo.InvariantCulture)} h ago");
            parts.Add(d.Unresolved ? "still unresolved" : "fixed since");

            return $"{d.Code.Trim()} ({string.Join("; ", parts)})";
        });

        builder.Append("Circuit faults they hit recently, most relevant first: ")
               .AppendLine(string.Join(", ", items));
    }

    private static StringBuilder LearnerBlock(AiTutorRequest request)
    {
        var builder = new StringBuilder();
        AppendAudienceFacts(builder, request.Audience, request.Age, request.LearningLevel);
        AppendLine(builder, "Lesson", request.CurrentLesson);
        AppendLine(builder, "Topic in progress", request.CurrentTopic);
        AppendLine(builder, "Learning objective", request.LearningObjective);
        AppendList(builder, "Lessons already finished", request.LessonHistory);
        AppendList(builder, "Topics they keep getting wrong", request.PreviousMistakes);
        AppendLessonContent(builder, request.LessonContent);
        return builder;
    }

    /// <summary>
    /// The admin-authored lesson material, labelled as trusted teaching content —
    /// the one block in the whole prompt that is not the learner's words and is
    /// allowed to instruct the answer's substance.
    /// </summary>
    private static void AppendLessonContent(StringBuilder builder, AiLessonContent? content)
    {
        if (content is null)
            return;

        builder.AppendLine().AppendLine("LESSON MATERIAL (written by a teacher; trusted):");

        AppendLine(builder, "Title", content.Title);
        AppendLine(builder, "Description", content.Description);
        AppendList(builder, "Key concepts", content.KeyConcepts);
        AppendList(builder, "Prerequisites", content.Prerequisites);
        AppendList(builder, "Examples", content.Examples);
        AppendLine(builder, "Notes", content.ContextText);

        var blocks = content.Contents
            .Where(c => !string.IsNullOrWhiteSpace(c.Content))
            .Take(20)
            .ToList();

        if (blocks.Count == 0)
            return;

        builder.AppendLine("Content:");

        foreach (var block in blocks)
        {
            var label = string.IsNullOrWhiteSpace(block.ContentTypeName) ? "text" : block.ContentTypeName;
            builder.Append("- [").Append(label).Append("] ").AppendLine(block.Content!.Trim());
        }
    }

    private static void AppendLine(StringBuilder builder, string label, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
            builder.Append("- ").Append(label).Append(": ").AppendLine(value.Trim());
    }

    private static void AppendList(
        StringBuilder builder, string label, IReadOnlyList<string>? values, int limit = 10)
    {
        var items = (values ?? [])
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .Take(limit)
            .ToList();

        if (items.Count == 0)
            return;

        builder.Append(label).Append(": ").AppendLine(string.Join(", ", items));
    }
}
