using AssessmentBL;
using AssessmentBL.Services;

namespace Assessment.Tests;

/// <summary>
/// The adaptive placement rule.
///
/// It exists because the old placement asked about EVERY level — 4 questions each.
/// With 40 levels that is 160 questions before a child can enter the app, which
/// means in practice the test is never finished. Bisection finds the same boundary
/// in ~log₂(n) probes.
/// </summary>
public class PlacementSearchTests
{
    private const int PerStage = 3;
    private const int Cap = 20;

    private static IReadOnlySet<int> AllProbeable(int levelCount) =>
        Enumerable.Range(0, levelCount).ToHashSet();

    private static PlacementMove Next(
        int levelCount,
        IReadOnlyDictionary<int, bool> outcomes,
        int questionsAsked,
        IReadOnlySet<int>? probeable = null) =>
        PlacementSearch.Next(
            levelCount, probeable ?? AllProbeable(levelCount), outcomes, questionsAsked, PerStage, Cap);

    /// <summary>
    /// Runs a whole placement against a learner who has genuinely mastered the levels
    /// below <paramref name="trueBoundary"/> and nothing above it.
    /// </summary>
    private static (int PlacedRank, int Probes, int Questions) Simulate(
        int levelCount, int trueBoundary, int perStage = PerStage, int cap = Cap)
    {
        var outcomes = new Dictionary<int, bool>();
        var questions = 0;
        var probes = 0;

        while (true)
        {
            var move = PlacementSearch.Next(
                levelCount, AllProbeable(levelCount), outcomes, questions, perStage, cap);

            if (move.PlacedRank is int placed)
                return (placed, probes, questions);

            var rank = move.ProbeRank!.Value;
            outcomes[rank] = rank < trueBoundary;
            questions += perStage;
            probes++;
        }
    }

    [Fact]
    public void FortyLevels_AreResolvedInFarFewerThanFortyQuestions()
    {
        // THE point of the change. Every boundary in a 40-level track, and none of
        // them costs a child more than the cap.
        for (var boundary = 0; boundary <= 40; boundary++)
        {
            var (placed, probes, questions) = Simulate(levelCount: 40, trueBoundary: boundary);

            Assert.True(questions <= Cap, $"boundary {boundary} cost {questions} questions");
            Assert.True(probes <= 7, $"boundary {boundary} took {probes} probes");
            Assert.Equal(Math.Min(boundary, 39), placed);
        }
    }

    [Fact]
    public void TenLevels_AreResolvedExactly_AndCheaply()
    {
        for (var boundary = 0; boundary <= 10; boundary++)
        {
            var (placed, _, questions) = Simulate(levelCount: 10, trueBoundary: boundary);

            Assert.True(questions <= Cap);
            Assert.Equal(Math.Min(boundary, 9), placed);
        }
    }

    [Fact]
    public void AHundredLevels_StillFitTheCap()
    {
        // The cap is absolute, not a target: a curriculum can grow without the
        // placement test growing with it.
        var (_, _, questions) = Simulate(
            levelCount: 100,
            trueBoundary: 63,
            perStage: PlacementSearch.StageSize(100, PerStage, Cap),
            cap: Cap);

        Assert.True(questions <= Cap, $"cost {questions} questions");
    }

    [Fact]
    public void ALearnerWhoMastersNothing_IsPlacedAtTheFirstLevel()
        => Assert.Equal(0, Simulate(levelCount: 40, trueBoundary: 0).PlacedRank);

    [Fact]
    public void ALearnerWhoMastersEverything_IsPlacedAtTheLastLevel()
    {
        // Matches the pre-existing rule: there is nowhere above the top.
        Assert.Equal(39, Simulate(levelCount: 40, trueBoundary: 40).PlacedRank);
    }

    [Fact]
    public void ASingleLevelTrack_NeedsOneProbeAtMost()
    {
        var move = Next(levelCount: 1, new Dictionary<int, bool>(), questionsAsked: 0);

        Assert.True(move.IsComplete);
        Assert.Equal(0, move.PlacedRank);
    }

    [Fact]
    public void TheFirstProbeIsTheMiddle_NotTheBottom()
    {
        // Probing upward from level 1 is what made the old design cost a strong
        // learner dozens of stages.
        var move = Next(levelCount: 40, new Dictionary<int, bool>(), questionsAsked: 0);

        Assert.Equal(19, move.ProbeRank);
    }

    [Fact]
    public void MasteringAProbe_MovesTheSearchUp()
    {
        var move = Next(levelCount: 40, new Dictionary<int, bool> { [19] = true }, questionsAsked: 3);

        Assert.NotNull(move.ProbeRank);
        Assert.True(move.ProbeRank > 19);
    }

    [Fact]
    public void FailingAProbe_MovesTheSearchDown()
    {
        var move = Next(levelCount: 40, new Dictionary<int, bool> { [19] = false }, questionsAsked: 3);

        Assert.NotNull(move.ProbeRank);
        Assert.True(move.ProbeRank < 19);
    }

    [Fact]
    public void ALevelWithNoQuestions_IsAWallNobodyIsPlacedAbove()
    {
        // The pre-existing rule, preserved: the test must not skip a child past a
        // level it could not check. Level 5 has nothing to ask, so 5 is the ceiling
        // however well the learner does below it.
        var probeable = AllProbeable(40);
        probeable = probeable.Where(r => r != 5).ToHashSet();

        var outcomes = new Dictionary<int, bool>();
        var questions = 0;

        while (true)
        {
            var move = PlacementSearch.Next(40, probeable, outcomes, questions, PerStage, Cap);

            if (move.PlacedRank is int placed)
            {
                Assert.True(placed <= 5, $"placed at {placed}, above the wall at 5");
                return;
            }

            var rank = move.ProbeRank!.Value;
            Assert.NotEqual(5, rank);
            outcomes[rank] = true;
            questions += PerStage;
        }
    }

    [Fact]
    public void ATrackWithNoQuestionsAtAll_PlacesAtTheFirstLevel_WithoutAsking()
    {
        var move = PlacementSearch.Next(
            40, new HashSet<int>(), new Dictionary<int, bool>(), 0, PerStage, Cap);

        Assert.True(move.IsComplete);
        Assert.Equal(0, move.PlacedRank);
    }

    [Fact]
    public void RunningOutOfBudget_PlacesAtTheConservativeEnd_AndSaysSo()
    {
        // 18 asked of 20, so the next 3-question stage would break the cap.
        var move = Next(levelCount: 40, new Dictionary<int, bool> { [19] = true }, questionsAsked: 18);

        Assert.True(move.IsComplete);
        Assert.True(move.OutOfBudget);
        // lo is 20 after mastering 19 — the bottom of what is still in doubt, not the top.
        Assert.Equal(20, move.PlacedRank);
    }

    [Fact]
    public void ConvergingNormally_IsNotReportedAsOutOfBudget()
    {
        var move = Next(levelCount: 2, new Dictionary<int, bool> { [0] = false }, questionsAsked: 3);

        Assert.True(move.IsComplete);
        Assert.False(move.OutOfBudget);
    }

    [Fact]
    public void ContradictoryEvidence_PlacesAtTheLowestFailure()
    {
        // Monotonicity broken: mastered 5, failed 3. A learner who demonstrably has
        // not mastered 3 does not belong above it, whatever 5 said.
        var move = Next(
            levelCount: 40,
            new Dictionary<int, bool> { [3] = false, [5] = true },
            questionsAsked: 6);

        Assert.True(move.IsComplete);
        Assert.Equal(3, move.PlacedRank);
    }

    [Fact]
    public void ARankIsNeverProbedTwice()
    {
        var outcomes = new Dictionary<int, bool>();
        var questions = 0;

        while (true)
        {
            var move = PlacementSearch.Next(40, AllProbeable(40), outcomes, questions, PerStage, Cap);

            if (move.IsComplete)
                return;

            var rank = move.ProbeRank!.Value;
            Assert.False(outcomes.ContainsKey(rank), $"rank {rank} was probed twice");

            outcomes[rank] = rank < 12;
            questions += PerStage;
        }
    }

    [Fact]
    public void ANoLevelTrack_IsRefusedRatherThanGuessedAt()
        => Assert.Throws<ArgumentOutOfRangeException>(
            () => PlacementSearch.Next(0, new HashSet<int>(), new Dictionary<int, bool>(), 0, PerStage, Cap));
}

/// <summary>Choosing the stage size, and when to skip the search entirely.</summary>
public class PlacementStageSizeTests
{
    [Fact]
    public void ASmallCurriculumKeepsTheFullPreferredStage()
        => Assert.Equal(3, PlacementSearch.StageSize(levelCount: 3, preferredPerStage: 3, maxQuestions: 20));

    [Fact]
    public void AVeryLargeCurriculumShrinksTheStageToFitTheCap()
    {
        // 500 levels is ~9 probes; 20 ÷ 9 = 2 questions each.
        var size = PlacementSearch.StageSize(levelCount: 500, preferredPerStage: 4, maxQuestions: 20);

        Assert.InRange(size, 1, 4);
        Assert.True(size * 9 <= 20 + size);
    }

    [Fact]
    public void TheStageIsNeverZero()
    {
        // One question per level is a weak signal, but it is the only thing that fits
        // an enormous curriculum — and it beats refusing to place the learner.
        Assert.True(PlacementSearch.StageSize(10_000, 4, 5) >= 1);
    }

    [Fact]
    public void ASmallCurriculumCostsLessThanAskingAboutEveryLevel()
    {
        // Three levels: bisection resolves any boundary in at most two probes, so it
        // is CHEAPER than the old exhaustive sweep's three — which is why there is no
        // second, exhaustive code path for small ladders. One implementation that is
        // always exercised beats two where the rare one rots.
        for (var boundary = 0; boundary <= 3; boundary++)
        {
            var outcomes = new Dictionary<int, bool>();
            var probes = 0;

            while (true)
            {
                var move = PlacementSearch.Next(
                    3, Enumerable.Range(0, 3).ToHashSet(), outcomes, probes * 4, 4, 20);

                if (move.IsComplete)
                    break;

                outcomes[move.ProbeRank!.Value] = move.ProbeRank!.Value < boundary;
                probes++;
            }

            Assert.True(probes <= 2, $"boundary {boundary} took {probes} probes");
        }
    }
}
