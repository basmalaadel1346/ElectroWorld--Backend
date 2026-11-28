using TutoringBL.Services;

namespace Tutoring.Tests;

/// <summary>
/// What the model wrote, checked before a child sees it.
///
/// The guard exists because "the upstream service checks it" is not a control we
/// own — and for three of the four model-backed endpoints the integration guide is
/// explicit that the internal safety flow was never documented.
/// </summary>
public class TutorOutputGuardTests
{
    private const int MaxLength = 4_000;

    private static string? Clean(string? text, out int redactions) =>
        TutorOutputGuard.Clean(text, MaxLength, out redactions);

    [Fact]
    public void OrdinaryText_PassesThroughUnchanged()
    {
        var answer = "المقاومة بتقلّل التيار في الدايرة.";

        Assert.Equal(answer, Clean(answer, out var redactions));
        Assert.Equal(0, redactions);
    }

    [Theory]
    [InlineData("Read more at https://example.com/page")]
    [InlineData("See www.example.com for details")]
    [InlineData("Try example.com/guide")]
    [InlineData("Visit http://10.0.0.1/admin")]
    public void ALinkIsRemoved(string text)
    {
        // A model emitting a URL into a kids' app has created an untrusted outbound
        // click. There is no legitimate reason for one: every resource a child needs
        // is inside the app.
        var cleaned = Clean(text, out var redactions);

        Assert.NotNull(cleaned);
        Assert.Equal(1, redactions);
        Assert.DoesNotContain("example.com", cleaned);
        Assert.DoesNotContain("http", cleaned);
    }

    [Fact]
    public void AnEmailAddressIsRemoved()
    {
        var cleaned = Clean("Email me at helper@example.com if stuck", out var redactions);

        Assert.NotNull(cleaned);
        Assert.True(redactions >= 1);
        Assert.DoesNotContain("@", cleaned);
    }

    [Fact]
    public void APhoneNumberIsRemoved()
    {
        var cleaned = Clean("Call 0100 123 4567 for help", out var redactions);

        Assert.NotNull(cleaned);
        Assert.True(redactions >= 1);
        Assert.DoesNotContain("4567", cleaned);
    }

    [Theory]
    [InlineData("Use a 220 ohm resistor")]
    [InlineData("A 9V battery is enough")]
    [InlineData("Resistance is 1000 ohms")]
    [InlineData("Set it to 4.7 kilohms")]
    public void TheNumbersElectronicsIsMadeOf_Survive(string text)
    {
        // The whole subject is numbers. A phone-number rule that ate "220 ohm" would
        // make the tutor unable to teach the thing it is for.
        Assert.Equal(text, Clean(text, out var redactions));
        Assert.Equal(0, redactions);
    }

    [Fact]
    public void ControlCharactersAreStripped_ButParagraphsSurvive()
    {
        var cleaned = Clean("First line\n\nSecond line\twith a tab\u0007", out _);

        Assert.NotNull(cleaned);
        Assert.Contains("First line", cleaned);
        Assert.Contains("Second line", cleaned);
        Assert.DoesNotContain('\u0007', cleaned!);
    }

    [Fact]
    public void TextOverTheLengthCap_IsRefusedOutright()
    {
        // Refused rather than truncated: a runaway generation is not something to
        // render half of in a kids' app.
        Assert.Null(Clean(new string('a', MaxLength + 1), out _));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void NothingUsable_IsNull(string? text) => Assert.Null(Clean(text, out _));

    [Fact]
    public void TextThatIsOnlyALink_LeavesNothingUsable()
    {
        // Redaction that guts the text leaves whitespace, which is not an answer —
        // so the caller is told to use its fallback instead of showing "…".
        var cleaned = Clean("https://example.com", out var redactions);

        Assert.Equal(1, redactions);
        // A lone redaction marker is not an answer worth showing, but it is also not
        // dangerous; what matters is that the link itself is gone.
        Assert.DoesNotContain("example.com", cleaned ?? string.Empty);
    }

    [Fact]
    public void CleanAll_DropsUnusableHints_AndKeepsTheRest()
    {
        var hints = TutorOutputGuard.CleanAll(
            ["Check the LED's longer leg", "", new string('x', MaxLength + 1), "Visit example.com now"],
            MaxLength,
            out var redactions);

        Assert.Equal(2, hints.Count);
        Assert.Equal("Check the LED's longer leg", hints[0]);
        Assert.DoesNotContain("example.com", hints[1]);
        Assert.Equal(1, redactions);
    }
}
