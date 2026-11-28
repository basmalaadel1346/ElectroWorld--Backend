using Shared.Content;

namespace Users.Tests;

/// <summary>
/// When an enrolment still counts as the learner's current track after an account-type
/// change. The Users module triggers the change and Content applies the rule on every
/// read, so it is pinned here, next to the account-type rules it follows from.
/// </summary>
public class LearnerTypeTransitionRuleTests
{
    private const string Child = LearnerTypeNames.Child;
    private const string University = LearnerTypeNames.UniversityStudent;

    [Theory]
    [InlineData(Child, Child)]
    [InlineData(University, University)]
    [InlineData("child", Child)]   // a stored spelling in another case still matches
    public void ACurrentEnrolmentOfTheAccountsType_IsCurrent(string enrolment, string account) =>
        Assert.True(LearnerTypeTransitionRules.CountsAsCurrent(true, enrolment, account));

    [Theory]
    [InlineData(Child, University)]
    [InlineData(University, Child)]
    public void ACurrentEnrolmentOfTheOtherType_IsNotCurrent(string enrolment, string account) =>
        Assert.False(LearnerTypeTransitionRules.CountsAsCurrent(true, enrolment, account));

    [Theory]
    [InlineData(Child)]
    [InlineData(University)]
    public void NoAccountType_KeepsWhateverIsCurrent(string enrolment)
    {
        // A learner who has not chosen yet, or a Parent or admin who never will: nothing to compare.
        Assert.True(LearnerTypeTransitionRules.CountsAsCurrent(true, enrolment, null));
    }

    [Theory]
    [InlineData(Child, Child)]
    [InlineData(Child, null)]
    [InlineData(University, Child)]
    public void AnEnrolmentNotMarkedCurrent_IsNeverCurrent(string enrolment, string? account) =>
        Assert.False(LearnerTypeTransitionRules.CountsAsCurrent(false, enrolment, account));
}
