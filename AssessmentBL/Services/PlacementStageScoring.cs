namespace AssessmentBL.Services
{
    /// <summary>
    /// How one placement stage is scored, and what makes a level "mastered".
    ///
    /// Pure, so the rule that decides a learner's starting level is pinned by tests
    /// rather than inferred from a database. These are the same rules the exhaustive
    /// placement applied — they moved here when the test became adaptive, because a
    /// rule that decides where a child starts should not live inside a method that
    /// also writes rows.
    /// </summary>
    public static class PlacementStageScoring
    {
        /// <summary>
        /// Grades one level's probe.
        ///
        /// Questions are weighed by their POINTS, not counted. A level whose four
        /// questions are worth 1, 1, 1 and 9 is mostly about the last one, and a learner
        /// who gets only that one right has shown more than one who got the other three:
        /// 9 of 12 points passes at 75%, while 3 of 4 questions counted naively would
        /// give the same 75% for much less understanding.
        /// </summary>
        /// <param name="pointsByQuestion">Every question of the stage, with the Points frozen when it was served.</param>
        /// <param name="wrongQuestionIds">Which of them were answered wrong.</param>
        /// <param name="passPercentage">The mastery threshold, INCLUSIVE.</param>
        public static PlacementStageScore Grade(
            IReadOnlyDictionary<int, int> pointsByQuestion,
            IReadOnlySet<int> wrongQuestionIds,
            decimal passPercentage)
        {
            ArgumentNullException.ThrowIfNull(pointsByQuestion);
            ArgumentNullException.ThrowIfNull(wrongQuestionIds);

            var totalPoints = 0;
            var earnedPoints = 0;
            var correct = 0;

            foreach (var (questionId, points) in pointsByQuestion)
            {
                totalPoints += points;

                if (wrongQuestionIds.Contains(questionId))
                    continue;

                correct++;
                earnedPoints += points;
            }

            var score = totalPoints == 0
                ? 0m
                : Math.Round(earnedPoints * 100m / totalPoints, 2, MidpointRounding.AwayFromZero);

            return new PlacementStageScore(
                QuestionsAsked: pointsByQuestion.Count,
                CorrectAnswers: correct,
                TotalPoints: totalPoints,
                EarnedPoints: earnedPoints,
                ScorePercentage: score,
                // A stage with no questions cannot be mastered. It is the same rule that
                // makes a level with no assessment a wall: nothing was demonstrated, so
                // nothing may be concluded, and a learner is never advanced past it.
                Mastered: pointsByQuestion.Count > 0 && score >= passPercentage);
        }
    }

    /// <param name="QuestionsAsked">Questions in the stage.</param>
    /// <param name="CorrectAnswers">How many were right — a count, whatever their points.</param>
    /// <param name="TotalPoints">Points of every question in the stage.</param>
    /// <param name="EarnedPoints">Points of the ones answered correctly.</param>
    /// <param name="ScorePercentage">Earned ÷ total × 100, 2dp, midpoint away from zero.</param>
    /// <param name="Mastered">The threshold was reached, so the search may look higher.</param>
    public sealed record PlacementStageScore(
        int QuestionsAsked,
        int CorrectAnswers,
        int TotalPoints,
        int EarnedPoints,
        decimal ScorePercentage,
        bool Mastered);
}
