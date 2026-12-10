using AssessmentBL.Services.Constants;

namespace AssessmentBL.Services
{
    /// <summary>
    /// The child's rank: the name the total XP on the progress screen has earned.
    ///
    /// Rank is DERIVED from XP and never stored. That makes it impossible to drift
    /// from the number printed beside it, needs no column and no migration, and
    /// leaves the one rule the product already chose alone: XP repeats on a retry,
    /// so a child who keeps practising keeps climbing.
    ///
    /// The ladder is sized to the content that exists today — 73 questions worth
    /// 78 XP in one clean pass. A ladder starting at 100 or 500 would be
    /// unreachable and would read as decoration, so the top rung sits at 65: a good
    /// first pass reaches it, a weak one needs another attempt.
    /// </summary>
    public static class ChildRank
    {
        /// <summary>One rung: the XP it starts at, and its name in both languages.</summary>
        public readonly record struct Rung(byte Level, int MinXp, string NameEn, string NameAr);

        /// <summary>
        /// The rungs, lowest first. Retune the numbers here and nowhere else:
        /// every caller reads the ladder through <see cref="Of"/> and
        /// <see cref="Next"/>.
        /// </summary>
        public static readonly IReadOnlyList<Rung> Ladder = new[]
        {
            new Rung(1, 0, "Spark", "شرارة"),
            new Rung(2, 10, "Current", "تيار"),
            new Rung(3, 25, "Circuit", "دائرة"),
            new Rung(4, 45, "Voltage", "جهد"),
            new Rung(5, 65, "Energy", "طاقة")
        };

        /// <summary>The rung a total XP has reached. Anything below the first rung reads as the first.</summary>
        public static Rung Of(int totalXp)
        {
            var reached = Ladder[0];
            foreach (var rung in Ladder)
                if (totalXp >= rung.MinXp)
                    reached = rung;
            return reached;
        }

        /// <summary>The next rung up, or null at the top of the ladder.</summary>
        public static Rung? Next(int totalXp)
        {
            foreach (var rung in Ladder)
                if (totalXp < rung.MinXp)
                    return rung;
            return null;
        }

        /// <summary>XP earned since the current rung began, for the progress bar.</summary>
        public static int XpIntoRank(int totalXp) => Math.Max(0, totalXp - Of(totalXp).MinXp);

        /// <summary>XP still needed for the next rung, or null at the top of the ladder.</summary>
        public static int? XpToNextRank(int totalXp) =>
            Next(totalXp) is { } next ? Math.Max(0, next.MinXp - totalXp) : null;

        /// <summary>A rung's name in the requested language; Arabic for anything but English.</summary>
        public static string Name(Rung rung, string language) =>
            language == ContentLanguages.English ? rung.NameEn : rung.NameAr;

        /// <summary>The name of the rung this XP has reached.</summary>
        public static string NameOf(int totalXp, string language) => Name(Of(totalXp), language);
    }
}
