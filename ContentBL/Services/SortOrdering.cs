using Shared.Common.Results;

namespace ContentBL.Services;

/// <summary>
/// Absolute ordering: the admin submits the complete list of IDs in the desired sequence,
/// and the server assigns <c>1..n</c> positions — replacing the legacy pairwise swap.
///
/// Rationale: pairwise swapping is not idempotent. If a request is sent twice (e.g., a mobile
/// client retries after a network drop, or an admin double-clicks), the items swap back to
/// their original positions, silently desynchronizing the UI from the database. Absolute
/// ordering declares the desired end state, so applying it ten times yields the same result as once.
/// </summary>
public static class SortOrdering
{
    /// <summary>
    /// Verifies that the submitted sequence covers the entire collection with each item appearing
    /// exactly once. Any missing, duplicate, or unknown ID is rejected to prevent a stale client
    /// from overwriting the collection with a partial ordering.
    /// </summary>
    public static Result Validate(IReadOnlyList<int> orderedIds, IReadOnlyCollection<int> existingIds)
    {
        if (orderedIds is null || orderedIds.Count == 0)
            return Result.Failure("قائمة الترتيب فارغة");

        var existing = existingIds.ToHashSet();
        var seen = new HashSet<int>(orderedIds.Count);

        foreach (var id in orderedIds)
        {
            if (!seen.Add(id))
                return Result.Failure($"العنصر رقم {id} مكرر في قائمة الترتيب");

            if (!existing.Contains(id))
                return Result.Failure($"العنصر رقم {id} مش من ضمن العناصر اللي بتترتب");
        }

        var missing = existing.Where(id => !seen.Contains(id)).OrderBy(id => id).ToList();

        return missing.Count > 0
            ? Result.Failure($"لازم تبعت الترتيب كامل؛ العناصر الناقصة: {string.Join("، ", missing)}")
            : Result.Success();
    }

    /// <summary>
    /// Maps each ID to its new <c>1..n</c> position. Mutating the actual entities remains the
    /// caller service's responsibility so this helper stays pure and persistence-agnostic.
    /// </summary>
    public static Dictionary<int, int> Positions(IReadOnlyList<int> orderedIds)
    {
        var positions = new Dictionary<int, int>(orderedIds.Count);

        for (var i = 0; i < orderedIds.Count; i++)
            positions[orderedIds[i]] = i + 1;

        return positions;
    }
}
