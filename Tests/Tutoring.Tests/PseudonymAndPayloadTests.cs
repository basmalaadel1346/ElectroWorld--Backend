using Microsoft.Extensions.Options;
using Shared.Tutoring;
using Shared.Tutoring.Contracts;
using Shared.Users;

namespace Tutoring.Tests;

/// <summary>
/// The learner id sent to the third-party AI service.
///
/// Sending a real user id would hand an outside vendor a permanent, global handle
/// on one child: every question, every wrong answer and every project they ever
/// ask about, joinable across features and across time.
/// </summary>
public class LearnerPseudonymTests
{
    private static ILearnerPseudonym Build(string secret = "a-long-enough-development-signing-secret-value") =>
        new HmacLearnerPseudonym(Options.Create(new JwtSettings { SecretKey = secret }));

    [Fact]
    public void ThePseudonymIsNotTheUserId()
    {
        var userId = Guid.NewGuid();
        var pseudonym = Build().For(userId, LearnerPseudonymScopes.CircuitHints);

        Assert.DoesNotContain(userId.ToString("N"), pseudonym);
        Assert.DoesNotContain(userId.ToString("D"), pseudonym);
    }

    [Fact]
    public void ItIsStableForTheSameLearnerAndScope()
    {
        // The service needs continuity to be useful at all; what it must not have is
        // a handle it can join across purposes.
        var userId = Guid.NewGuid();
        var subject = Build();

        Assert.Equal(
            subject.For(userId, LearnerPseudonymScopes.HomeRecommendation),
            subject.For(userId, LearnerPseudonymScopes.HomeRecommendation));
    }

    [Fact]
    public void DifferentScopes_AreUnlinkable()
    {
        // THE point of the design: the vendor cannot tell that the child asking for
        // circuit hints is the child it recommends games to.
        var userId = Guid.NewGuid();
        var subject = Build();

        Assert.NotEqual(
            subject.For(userId, LearnerPseudonymScopes.CircuitHints),
            subject.For(userId, LearnerPseudonymScopes.GameRecommendation));
    }

    [Fact]
    public void DifferentLearners_GetDifferentPseudonyms()
    {
        var subject = Build();

        Assert.NotEqual(
            subject.For(Guid.NewGuid(), LearnerPseudonymScopes.CircuitHints),
            subject.For(Guid.NewGuid(), LearnerPseudonymScopes.CircuitHints));
    }

    [Fact]
    public void RotatingTheSecret_OrphansEveryPreviouslySentId()
    {
        // Which is what makes the scheme revocable: a leak at the vendor can be made
        // worthless by a key rotation we already know how to do.
        var userId = Guid.NewGuid();

        Assert.NotEqual(
            Build("first-development-signing-secret-value-here").For(userId, LearnerPseudonymScopes.CircuitHints),
            Build("second-development-signing-secret-value-here").For(userId, LearnerPseudonymScopes.CircuitHints));
    }

    [Fact]
    public void ItFitsTheFieldsOneToHundredCharacterLimit()
    {
        var pseudonym = Build().For(Guid.NewGuid(), LearnerPseudonymScopes.CircuitHints);

        Assert.InRange(pseudonym.Length, 1, 100);
    }

    [Fact]
    public void AMissingSigningSecret_IsRefusedRatherThanWorkedAround()
    {
        // The alternative to a key is sending a real user id, which is not an
        // acceptable degradation — so this fails loudly at startup instead.
        Assert.Throws<InvalidOperationException>(() => Build(secret: string.Empty));
    }

    [Fact]
    public void AnUnscopedPseudonym_IsRefused()
        => Assert.Throws<ArgumentException>(() => Build().For(Guid.NewGuid(), " "));
}

/// <summary>
/// Clamping every bounded field before the request leaves us. The AI service
/// answers 422 on anything out of range, and a 422 there is our bug that the CHILD
/// would see as a failed question.
/// </summary>
public class AiPayloadLimitTests
{
    [Fact]
    public void TextIsTruncatedToTheDocumentedLimit()
        => Assert.Equal(10, AiPayloadLimits.Text(new string('a', 50), 10).Length);

    [Fact]
    public void BlankTextBecomesEmpty_WhichTheServiceReadsAsNotSupplied()
    {
        Assert.Equal(string.Empty, AiPayloadLimits.Text(null, 10));
        Assert.Equal(string.Empty, AiPayloadLimits.Text("   ", 10));
    }

    [Fact]
    public void AnOptionalFieldStaysNullRatherThanBecomingEmpty()
        => Assert.Null(AiPayloadLimits.OptionalText("  ", 10));

    [Fact]
    public void HistoryKeepsItsNewestEntries()
    {
        // The service reads the LAST few items of a history list, so the tail is what
        // must survive a truncation.
        var kept = AiPayloadLimits.RecentItems(["one", "two", "three", "four"], 2);

        Assert.Equal(new[] { "three", "four" }, kept.ToArray());
    }

    [Fact]
    public void GapsAndComponentsKeepTheirLeadingEntries()
    {
        // The recommendation endpoints take the FIRST gap and ignore the rest, so the
        // caller has already put the most important one first.
        var kept = AiPayloadLimits.LeadingItems(["first", "second", "third"], 2);

        Assert.Equal(new[] { "first", "second" }, kept.ToArray());
    }

    [Fact]
    public void BlankListEntriesAreDropped()
        => Assert.Equal(2, AiPayloadLimits.RecentItems(["a", "  ", null, "b"], 10).Count);

    [Theory]
    [InlineData(3, 6)]
    [InlineData(6, 6)]
    [InlineData(10, 10)]
    [InlineData(14, 14)]
    // A Child account may be 15 (6–15); the service's schema still stops at 14.
    [InlineData(15, 14)]
    [InlineData(19, 14)]
    [InlineData(null, 10)]
    public void AgeIsClampedIntoTheRangeTheServiceAccepts(int? age, int expected)
    {
        // A learner whose stored age is outside 6–14, or unknown, must still be able
        // to ask a question: the alternative is a 422 they cannot act on.
        Assert.Equal(expected, AiPayloadLimits.Age(age));
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(2, 2)]
    [InlineData(0, 1)]
    [InlineData(7, 1)]
    [InlineData(null, 1)]
    public void LearningLevelIsOnlyEverOneOrTwo(int? level, int expected)
        => Assert.Equal(expected, AiPayloadLimits.LearningLevel(level));
}

/// <summary>The service accepts only "ar" and "en", and a bad header must never fail a question.</summary>
public class AiTutorLanguageTests
{
    [Theory]
    [InlineData("en", "en")]
    [InlineData("EN", "en")]
    [InlineData("en-US", "en")]
    [InlineData("ar", "ar")]
    [InlineData("ar-EG", "ar")]
    [InlineData("fr", "ar")]
    [InlineData("", "ar")]
    [InlineData(null, "ar")]
    public void AnythingUnrecognisedFallsBackToArabic(string? sent, string expected)
        => Assert.Equal(expected, AiTutorLanguages.Normalize(sent));

    [Theory]
    [InlineData("male", "male")]
    [InlineData("FEMALE", "female")]
    [InlineData("nonsense", "neutral")]
    [InlineData(null, "neutral")]
    public void GenderNormalizesToTheThreeTheServiceAccepts(string? sent, string expected)
        => Assert.Equal(expected, AiTutorGenders.Normalize(sent));
}

/// <summary>FastAPI's 422 body, parsed so a contract bug names the field that was wrong.</summary>
public class AiValidationErrorTests
{
    [Fact]
    public void ItDescribesTheOffendingFieldForALogLine()
    {
        var error = new AiValidationError
        {
            Detail =
            [
                new AiValidationErrorDetail
                {
                    Loc = ["body", "age"],
                    Msg = "Input should be greater than or equal to 6",
                    Type = "greater_than_equal"
                }
            ]
        };

        Assert.Equal("body.age: Input should be greater than or equal to 6", error.Describe());
    }

    [Fact]
    public void AnEmptyDetailStillDescribesSomething()
        => Assert.Equal("no detail", new AiValidationError().Describe());
}
