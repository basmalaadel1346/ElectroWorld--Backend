using Shared.Tutoring.Contracts;
using TutoringBL.Services;

namespace Tutoring.Tests;

/// <summary>
/// The game the server picks when the AI cannot (<see cref="LocalGameRules"/>): it must not
/// offer the game just played, and a relevant lab error must ask for a circuit game.
/// </summary>
public class LocalGameRulesTests
{
    [Fact]
    public void ARelevantLabErrorAsksForACircuitGame_EvenWithAGap()
    {
        var choice = LocalGameRules.Choose(hasRelevantLabError: true, hasGap: true, lastGameType: null);

        Assert.Equal(AiGameTypes.CircuitBuilder, choice.GameType);
        Assert.Equal(LocalGameFocus.LabError, choice.Focus);
    }

    [Fact]
    public void AfterBuildingCircuits_TheLabStillGetsACircuitGame_ButAnotherOne()
    {
        var choice = LocalGameRules.Choose(hasRelevantLabError: true, hasGap: false, lastGameType: AiGameTypes.CircuitBuilder);

        Assert.Equal(AiGameTypes.FindMistake, choice.GameType);
        Assert.Contains(choice.GameType, LocalGameRules.ForLabError);
    }

    [Theory]
    [InlineData(null, AiGameTypes.FindMistake)]
    [InlineData(AiGameTypes.FindMistake, AiGameTypes.Sort)]
    [InlineData("FIND_MISTAKE", AiGameTypes.Sort)]          // the stored spelling is not trusted to be canonical
    [InlineData(AiGameTypes.Memory, AiGameTypes.FindMistake)]
    public void AGapGetsADrill_NeverTheOneJustPlayed(string? last, string expected)
    {
        var choice = LocalGameRules.Choose(hasRelevantLabError: false, hasGap: true, lastGameType: last);

        Assert.Equal(expected, choice.GameType);
        Assert.Equal(LocalGameFocus.Gap, choice.Focus);
    }

    [Theory]
    [InlineData(null, AiGameTypes.Matching)]
    [InlineData(AiGameTypes.Matching, AiGameTypes.Memory)]
    [InlineData(AiGameTypes.CircuitBuilder, AiGameTypes.Matching)]
    public void WithNothingToFix_ItKeepsThingsSharp_AndVaries(string? last, string expected)
    {
        var choice = LocalGameRules.Choose(hasRelevantLabError: false, hasGap: false, lastGameType: last);

        Assert.Equal(expected, choice.GameType);
        Assert.Equal(LocalGameFocus.Practice, choice.Focus);
    }

    [Fact]
    public void EveryLocalChoiceIsAGameTheAppHasAScreenFor()
    {
        foreach (var game in LocalGameRules.ForLabError.Concat(LocalGameRules.ForGap).Concat(LocalGameRules.ForPractice))
            Assert.Contains(game, AiGameTypes.All);

        // Each list has an alternative, so "not the one just played" can always be honoured.
        Assert.All(new[] { LocalGameRules.ForLabError, LocalGameRules.ForGap, LocalGameRules.ForPractice },
            list => Assert.True(list.Distinct().Count() >= 2));
    }
}
