namespace AssessmentBL.Services
{
    /// <summary>
    /// The adaptive placement rule: find the first level a learner has NOT mastered,
    /// by probing as few of them as possible.
    ///
    /// **Why it replaced asking about every level.** The old placement sampled every
    /// level — 4 questions each. With 3 levels that is 12 questions and fine. With 40
    /// levels it is 160, and a child cannot enter the app without answering all of
    /// them. Nobody does that, so in practice the test would simply never be finished.
    ///
    /// **The search.** The levels are ordered, and mastery is assumed monotonic: a
    /// learner who masters level 20 would master level 19. That makes "the first
    /// level not mastered" a boundary, and a boundary is found by bisection — about
    /// log₂(n) probes. 40 levels is ~6 probes; at 3 questions each that is 18
    /// questions, under the cap, for a curriculum of any size.
    ///
    /// **The assumption is the cost, and it is the honest trade.** Bisection can be
    /// wrong where the old sweep could not: a learner with a hole at level 3 who
    /// masters level 10 is placed at 11. But the sweep's accuracy was unreachable —
    /// it required answering 160 questions — and a placement that is occasionally one
    /// level generous beats one nobody completes. The first lesson quiz corrects it.
    ///
    /// **Two hard walls the search must respect:**
    ///
    /// * A level with no assessment questions cannot be shown mastered, so a learner
    ///   is never placed above it. That was true of the old engine and stays true
    ///   here — the test must not skip a child past a level it could not check.
    /// * The question budget. When it runs out mid-search the learner is placed at
    ///   the lowest level still in doubt, which is the conservative end of the range.
    ///
    /// Pure and stateless: the state is derived from the stages already recorded, so
    /// there is no search cursor to persist, go stale, or disagree with the answers.
    /// </summary>
    public static class PlacementSearch
    {
        /// <summary>
        /// The next move, given what the probed levels have shown so far.
        /// </summary>
        /// <param name="levelCount">Levels in the track, in learning order.</param>
        /// <param name="probeableRanks">
        /// Ranks that HAVE assessment questions. A rank outside this set is a wall:
        /// nothing can be concluded about it, so nobody is placed above it.
        /// </param>
        /// <param name="outcomes">What each probed rank showed. Ranks only appear once.</param>
        /// <param name="questionsAsked">Questions spent so far.</param>
        /// <param name="questionsPerStage">Questions the next stage would cost.</param>
        /// <param name="maxQuestions">The hard cap.</param>
        public static PlacementMove Next(
            int levelCount,
            IReadOnlySet<int> probeableRanks,
            IReadOnlyDictionary<int, bool> outcomes,
            int questionsAsked,
            int questionsPerStage,
            int maxQuestions)
        {
            ArgumentNullException.ThrowIfNull(probeableRanks);
            ArgumentNullException.ThrowIfNull(outcomes);

            if (levelCount <= 0)
                throw new ArgumentOutOfRangeException(
                    nameof(levelCount), "A placement needs at least one level.");

            // The wall: the lowest level nothing can be concluded about. A learner is
            // never placed above it, however well they do below it.
            var wall = FirstUnprobeable(levelCount, probeableRanks);

            // What the answers have narrowed the boundary to. Everything below lo is
            // mastered; the answer is at or below hi.
            var lo = 0;
            var hi = Math.Min(wall, levelCount - 1);

            foreach (var (rank, mastered) in outcomes.OrderBy(o => o.Key))
            {
                if (mastered)
                    lo = Math.Max(lo, rank + 1);
                else
                    hi = Math.Min(hi, rank);
            }

            // Contradictory evidence — mastered level 5, failed level 3 — breaks the
            // monotonicity assumption. Place at the LOWEST failure: a learner who has
            // demonstrably not mastered level 3 does not belong above it, whatever
            // level 5 said.
            if (lo > hi)
                return PlacementMove.Place(hi);

            if (lo == hi)
                return PlacementMove.Place(lo);

            // Budget. Checked against the stage about to be served, not against the
            // one just finished, so the cap is never exceeded rather than merely
            // noticed afterwards.
            if (questionsAsked + questionsPerStage > maxQuestions)
                return PlacementMove.Place(lo, outOfBudget: true);

            var probe = NearestProbeable(lo, hi, probeableRanks);

            // Nothing left in the range can be asked about, so there is nothing more
            // to learn: the conservative end of the range is the answer.
            return probe is int rankToProbe
                ? PlacementMove.Probe(rankToProbe)
                : PlacementMove.Place(lo);
        }

        /// <summary>
        /// The lowest rank with no questions, or <paramref name="levelCount"/> when
        /// every level has some.
        /// </summary>
        private static int FirstUnprobeable(int levelCount, IReadOnlySet<int> probeableRanks)
        {
            for (var rank = 0; rank < levelCount; rank++)
            {
                if (!probeableRanks.Contains(rank))
                    return rank;
            }

            return levelCount;
        }

        /// <summary>
        /// The probeable rank closest to the middle of [lo, hi], or null when none is.
        ///
        /// The midpoint is what makes the search logarithmic; searching outward from it
        /// keeps that property when the exact midpoint happens to have no questions,
        /// instead of falling back to a linear walk.
        /// </summary>
        private static int? NearestProbeable(int lo, int hi, IReadOnlySet<int> probeableRanks)
        {
            var mid = lo + (hi - lo) / 2;

            for (var offset = 0; offset <= hi - lo; offset++)
            {
                if (mid - offset >= lo && probeableRanks.Contains(mid - offset))
                    return mid - offset;

                if (mid + offset <= hi && probeableRanks.Contains(mid + offset))
                    return mid + offset;
            }

            return null;
        }

        /// <summary>
        /// Questions each stage should ask, so a full search fits the budget.
        ///
        /// A bisection over <paramref name="levelCount"/> levels takes about
        /// ⌈log₂(n+1)⌉ probes, so the per-stage size is the budget divided by that —
        /// clamped to the configured size, because a bigger stage than asked for is
        /// not an improvement.
        ///
        /// It is a floor of 1: one question per level is a weak signal, but it is the
        /// only thing that fits a very large curriculum, and it beats refusing to
        /// place the learner at all.
        /// </summary>
        public static int StageSize(int levelCount, int preferredPerStage, int maxQuestions)
        {
            if (levelCount <= 1)
                return Math.Clamp(preferredPerStage, 1, Math.Max(maxQuestions, 1));

            var probes = (int)Math.Ceiling(Math.Log2(levelCount + 1));

            return Math.Clamp(maxQuestions / Math.Max(probes, 1), 1, Math.Max(preferredPerStage, 1));
        }

    }

    /// <param name="ProbeRank">The level rank to ask about next. Null once the search is done.</param>
    /// <param name="PlacedRank">The rank to place the learner at. Null while probing.</param>
    /// <param name="OutOfBudget">
    /// The search stopped because the question cap was reached rather than because it
    /// converged. The placement is the conservative end of the remaining range.
    /// </param>
    public sealed record PlacementMove(int? ProbeRank, int? PlacedRank, bool OutOfBudget)
    {
        public bool IsComplete => PlacedRank is not null;

        public static PlacementMove Probe(int rank) => new(rank, null, false);

        public static PlacementMove Place(int rank, bool outOfBudget = false) =>
            new(null, Math.Max(rank, 0), outOfBudget);
    }
}
