using AssessmentBL.Services;
using AssessmentBL.Services.Constants;
using Xunit;

namespace Assessment.Tests;

/// <summary>
/// Pins the rank ladder: which rung a total XP reaches, where the boundaries sit,
/// and how much XP is left for the next one. Rank is derived from XP, so these
/// rules are the whole of it.
/// </summary>
public class ChildRankTests
{
    [Theory]
    [InlineData(0, 1)]
    [InlineData(9, 1)]
    [InlineData(10, 2)]
    [InlineData(24, 2)]
    [InlineData(25, 3)]
    [InlineData(44, 3)]
    [InlineData(45, 4)]
    [InlineData(64, 4)]
    [InlineData(65, 5)]
    [InlineData(4000, 5)]
    public void TotalXp_LandsOnTheRungWhoseThresholdItPassed(int totalXp, byte level)
        => Assert.Equal(level, ChildRank.Of(totalXp).Level);

    [Fact]
    public void XpBelowTheFirstRung_ReadsAsTheFirst()
        => Assert.Equal(1, ChildRank.Of(-5).Level);

    [Fact]
    public void AtTheTop_ThereIsNoNextRung()
    {
        Assert.Null(ChildRank.Next(65));
        Assert.Null(ChildRank.XpToNextRank(65));
    }

    [Fact]
    public void OneXpBelowTheTop_StillHasOneLeft()
    {
        Assert.Equal((byte)5, ChildRank.Next(64)!.Value.Level);
        Assert.Equal(1, ChildRank.XpToNextRank(64));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(7, 7)]
    [InlineData(10, 0)]
    [InlineData(31, 6)]
    public void XpIntoRank_CountsFromTheCurrentRung(int totalXp, int into)
        => Assert.Equal(into, ChildRank.XpIntoRank(totalXp));

    [Fact]
    public void Name_FollowsTheRequestedLanguage()
    {
        Assert.Equal("شرارة", ChildRank.NameOf(0, ContentLanguages.Arabic));
        Assert.Equal("Spark", ChildRank.NameOf(0, ContentLanguages.English));
        Assert.Equal("طاقة", ChildRank.NameOf(500, ContentLanguages.Arabic));
        Assert.Equal("Energy", ChildRank.NameOf(500, ContentLanguages.English));
    }

    [Fact]
    public void Ladder_StartsAtZero_AndClimbsOneLevelAtATime()
    {
        Assert.Equal(0, ChildRank.Ladder[0].MinXp);
        Assert.Equal((byte)1, ChildRank.Ladder[0].Level);

        for (var i = 1; i < ChildRank.Ladder.Count; i++)
        {
            Assert.True(ChildRank.Ladder[i].MinXp > ChildRank.Ladder[i - 1].MinXp,
                $"rung {i} must start above rung {i - 1}");
            Assert.Equal(ChildRank.Ladder[i - 1].Level + 1, ChildRank.Ladder[i].Level);
        }
    }

    /// <summary>
    /// A clean first pass over every question that exists today is worth 78 XP, so
    /// the top rung has to be inside that: a ladder nobody can climb is decoration.
    /// </summary>
    [Fact]
    public void TheTopRung_IsReachableInOneCleanPass()
        => Assert.True(ChildRank.Ladder[^1].MinXp <= 78);
}
