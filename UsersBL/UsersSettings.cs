using Shared.Content;

namespace UsersBL;


public sealed class UsersSettings
{
    public const string SectionName = "Users";

    public int ChildMinAge { get; set; } = 6;

    public int ChildMaxAge { get; set; } = 15;

    public int UniversityMinAge { get; set; } = 16;

    public int MaxAge { get; set; } = 100;

    /// <summary>
    /// Development only: when the reset email cannot be sent (no SMTP configured locally),
    /// write the reset code to the log so a developer can finish the flow. Off by default,
    /// and it must stay off in production — the code in a log is the account in a log.
    /// </summary>
    public bool LogResetCodeWhenEmailFails { get; set; }

    /// <summary>(min, max) for an account type; for no type yet, the union of both.</summary>
    public (int Min, int Max) AgeRange(string? accountType) => LearnerTypeNames.Normalize(accountType) switch
    {
        LearnerTypeNames.Child => (Math.Max(1, ChildMinAge), Math.Max(ChildMinAge, ChildMaxAge)),
        LearnerTypeNames.UniversityStudent => (Math.Max(1, UniversityMinAge), Math.Max(UniversityMinAge, MaxAge)),
        _ => (Math.Max(1, Math.Min(ChildMinAge, UniversityMinAge)), Math.Max(ChildMaxAge, MaxAge))
    };

    public bool AgeFits(int? age, string? accountType)
    {
        if (age is not int years)
            return true;

        var (min, max) = AgeRange(accountType);
        return years >= min && years <= max;
    }


    /// <summary>
    /// Handle users settings validation in a way that allows the host to start and log the errors,
    /// rather than throwing an exception at startup.
    /// This is important for environments where configuration might be managed externally and could be incorrect,
    /// allowing for easier diagnosis and correction without preventing the application from running.
    /// </summary>
    public IReadOnlyList<string> ConfigurationErrors()
    {
        var errors = new List<string>();

        if (ChildMinAge < 1)
            errors.Add($"Users:ChildMinAge ({ChildMinAge}) must be at least 1.");

        if (UniversityMinAge < 1)
            errors.Add($"Users:UniversityMinAge ({UniversityMinAge}) must be at least 1.");

        if (ChildMinAge > ChildMaxAge)
            errors.Add($"Users:ChildMinAge ({ChildMinAge}) is above Users:ChildMaxAge ({ChildMaxAge}).");

        if (UniversityMinAge > MaxAge)
            errors.Add($"Users:UniversityMinAge ({UniversityMinAge}) is above Users:MaxAge ({MaxAge}).");

        // A gap only means something once each range is a range.
        if (errors.Count > 0)
            return errors;

        // Registration accepts every age from the lower range's start to the higher
        // range's end; the two ranges cover all of it only if the second starts no later
        // than one year after the first ends. Ordered by start, so a configuration that
        // puts the university range first is judged the same way.
        var (first, second) = ChildMinAge <= UniversityMinAge
            ? ((Min: ChildMinAge, Max: ChildMaxAge), (Min: UniversityMinAge, Max: MaxAge))
            : ((Min: UniversityMinAge, Max: MaxAge), (Min: ChildMinAge, Max: ChildMaxAge));

        if (first.Max + 1 < second.Min)
        {
            var from = first.Max + 1;
            var to = second.Min - 1;
            var ages = from == to ? $"Age {from} fits" : $"Ages {from}–{to} fit";

            errors.Add(
                $"{ages} no account type (Child {ChildMinAge}–{ChildMaxAge}, University Student " +
                $"{UniversityMinAge}–{MaxAge}), yet registration accepts {(from == to ? "it" : "them")}: such a learner " +
                "could never choose a type. Make Users:ChildMaxAge + 1 reach Users:UniversityMinAge.");
        }

        return errors;
    }

    public string AgeMessage(string? accountType)
    {
        var (min, max) = AgeRange(accountType);

        return LearnerTypeNames.Normalize(accountType) switch
        {
            LearnerTypeNames.Child => $"سن حساب الطفل لازم يكون بين {min} و {max} سنة",
            LearnerTypeNames.UniversityStudent => $"سن حساب الطالب الجامعي لازم يكون {min} سنة أو أكتر",
            _ => $"السن لازم يكون بين {min} و {max} سنة"
        };
    }
}
