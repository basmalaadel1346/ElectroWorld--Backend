namespace AIIntegration.Prompts;

/// <summary>
/// One built prompt, in three pieces because they have three different lifetimes.
///
/// <list type="bullet">
/// <item><see cref="Preamble"/> — the guardrails, the audience profile, the task
/// rules and the curriculum block. Identical for every learner on the same
/// audience, feature and subject, which is what makes it worth a cache
/// breakpoint.</item>
/// <item><see cref="LearnerContext"/> — this learner's age, level, history and
/// mistakes. Different on every call, so it sits AFTER the breakpoint; putting it
/// in the cached block would invalidate the cache on every request and cost more
/// than not caching at all.</item>
/// <item><see cref="UserMessage"/> — the learner's own fenced words plus the
/// question being asked of the model.</item>
/// </list>
/// </summary>
/// <param name="Preamble">Stable. Sent as the first system block, with a cache breakpoint.</param>
/// <param name="LearnerContext">Volatile. Sent as the second system block, uncached.</param>
/// <param name="UserMessage">The single user turn.</param>
public sealed record TutorPrompt(string Preamble, string LearnerContext, string UserMessage);
