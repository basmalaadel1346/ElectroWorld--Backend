namespace Shared.Tutoring;

/// <summary>
/// Turns one of our user ids into a stable, opaque identifier safe to hand to a
/// third party.
///
/// The AI service's <c>learner_id</c> field exists so it can echo an id back and
/// (potentially) correlate a learner's calls. Sending the real
/// <c>Users.Users.Id</c> would hand an outside vendor a permanent, global handle
/// on one child: every question, every wrong answer and every project they ever
/// ask about, joinable across features and across time, and joinable with our own
/// database if the two ever met. A child's curiosity is exactly the kind of
/// record that must not become someone else's dataset.
///
/// So the id we send is an HMAC of the user id under a server-held secret,
/// scoped by purpose:
///
/// * **Opaque** — it cannot be reversed into a user id.
/// * **Unlinkable across purposes** — the recommendation scope and the circuit
///   scope produce different ids for the same child, so the vendor cannot join
///   them.
/// * **Stable within a purpose** — the service still gets the continuity it
///   needs.
/// * **Revocable** — rotating the secret orphans every previously sent id.
///
/// Implemented in <c>Shared/Tutoring/HmacLearnerPseudonym</c>.
/// </summary>
public interface ILearnerPseudonym
{
    /// <summary>
    /// The pseudonym for this user within <paramref name="scope"/>. Always 1–100
    /// characters, which is the field's limit. The same (user, scope) always
    /// yields the same value; different scopes never do.
    /// </summary>
    string For(Guid userId, string scope);
}

/// <summary>
/// The purposes a pseudonym may be issued for. One per outbound feature, so two
/// features' ids can never be joined by the party receiving them.
/// </summary>
public static class LearnerPseudonymScopes
{
    public const string CircuitHints = "circuit-hints";
    public const string HomeRecommendation = "home-recommendation";
    public const string GameRecommendation = "game-recommendation";
}
