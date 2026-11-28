using Shared.Content;
using UsersBL;

namespace Users.Tests;

/// <summary>
/// The age rules per account type, at every boundary, with the shipped defaults:
/// Child 6–15, University Student 16–100, no type yet 6–100.
///
/// The ages that matter are the edges — 5 and 6, 15 and 16, 100 and 101 — because an
/// off-by-one there is exactly the bug that left age 15 fitting no type.
/// </summary>
public class AgeRuleTests
{
    private static readonly UsersSettings Defaults = new();

    private const string Child = LearnerTypeNames.Child;
    private const string University = LearnerTypeNames.UniversityStudent;

    [Fact]
    public void TheDefaultsAreChild6To15_University16To100()
    {
        Assert.Equal((6, 15), Defaults.AgeRange(Child));
        Assert.Equal((16, 100), Defaults.AgeRange(University));
        Assert.Equal((6, 100), Defaults.AgeRange(null));
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(6, true)]
    [InlineData(15, true)]
    [InlineData(16, false)]
    [InlineData(100, false)]
    [InlineData(101, false)]
    public void AChildAccount(int age, bool fits) => Assert.Equal(fits, Defaults.AgeFits(age, Child));

    [Theory]
    [InlineData(5, false)]
    [InlineData(6, false)]
    [InlineData(15, false)]
    [InlineData(16, true)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void AUniversityStudentAccount(int age, bool fits) => Assert.Equal(fits, Defaults.AgeFits(age, University));

    [Theory]
    [InlineData(5, false)]
    [InlineData(6, true)]
    [InlineData(15, true)]
    [InlineData(16, true)]
    [InlineData(100, true)]
    [InlineData(101, false)]
    public void NoTypeYet_AcceptsEitherTypesRange(int age, bool fits) => Assert.Equal(fits, Defaults.AgeFits(age, null));

    [Theory]
    [InlineData(Child)]
    [InlineData(University)]
    [InlineData(null)]
    public void AnUnknownAge_FitsEveryType(string? accountType) => Assert.True(Defaults.AgeFits(null, accountType));

    [Fact]
    public void FifteenFitsChild_TheGapIsClosed()
    {
        Assert.True(Defaults.AgeFits(15, Child));
        Assert.False(Defaults.AgeFits(15, University));
    }

    [Fact]
    public void EveryAgeRegistrationAccepts_FitsAtLeastOneType()
    {
        var (min, max) = Defaults.AgeRange(null);

        for (var age = min; age <= max; age++)
            Assert.True(Defaults.AgeFits(age, Child) || Defaults.AgeFits(age, University), $"age {age} fits no type");
    }

    [Theory]
    [InlineData("child", 6, 15)]
    [InlineData(" CHILD ", 6, 15)]
    [InlineData("universitystudent", 16, 100)]
    public void TheTypeIsReadCaseInsensitively(string accountType, int min, int max) =>
        Assert.Equal((min, max), Defaults.AgeRange(accountType));

    [Theory]
    [InlineData("")]
    [InlineData("Parent")]
    [InlineData("Student")]
    public void AnythingThatIsNotAType_GetsTheNoTypeRange(string accountType) =>
        Assert.Equal(Defaults.AgeRange(null), Defaults.AgeRange(accountType));

    [Fact]
    public void TheMessages_NameTheRangeThatApplied()
    {
        Assert.Equal("سن حساب الطفل لازم يكون بين 6 و 15 سنة", Defaults.AgeMessage(Child));
        Assert.Equal("سن حساب الطالب الجامعي لازم يكون 16 سنة أو أكتر", Defaults.AgeMessage(University));
        Assert.Equal("السن لازم يكون بين 6 و 100 سنة", Defaults.AgeMessage(null));
    }

    [Fact]
    public void TheMessages_FollowTheConfiguration()
    {
        var settings = new UsersSettings { ChildMinAge = 7, ChildMaxAge = 17, UniversityMinAge = 18, MaxAge = 90 };

        Assert.Equal("سن حساب الطفل لازم يكون بين 7 و 17 سنة", settings.AgeMessage(Child));
        Assert.Equal("سن حساب الطالب الجامعي لازم يكون 18 سنة أو أكتر", settings.AgeMessage(University));
        Assert.Equal("السن لازم يكون بين 7 و 90 سنة", settings.AgeMessage(null));
    }
}
