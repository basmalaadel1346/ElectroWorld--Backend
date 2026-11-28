using AssessmentDA.Context;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using AssessmentBL.Interfaces;
using AssessmentBL.Services;

namespace AssessmentBL
{
    public static class DependencyInjection
    {
        public static IServiceCollection AddAssessmentModule(this IServiceCollection services, IConfiguration configuration)
        {
            services.AddDbContext<AssessmentDbContext>(options =>
                options.UseSqlServer(configuration.GetConnectionString("DefaultConnection")));

            services.Configure<AssessmentSettings>(configuration.GetSection(AssessmentSettings.SectionName));

            services.AddScoped<IQuizAttemptService, QuizAttemptService>();
            services.AddScoped<IUserTopicStatService, UserTopicStatService>();
            services.AddScoped<IQuizService, QuizService>();

            // Who may author which quiz: the Platform admin every quiz, a University admin
            // the lesson and level quizzes of their own university (asked of Content
            // through Shared.Content.IContentScope).
            services.AddScoped<QuizAuthoringScope>();

            // Questions printed in an imported PDF arrive here as drafts (spec phase 2).
            services.AddScoped<Shared.Assessment.IImportedQuestionWriter, ImportedQuestionWriter>();

            // The backend's own hint-leak rule, offered to the AI integration so its
            // verify-and-fix loop can ask the model to rewrite a leaking hint.
            services.AddSingleton<Shared.Assessment.AI.IHintLeakCheck, HintLeakCheck>();
            services.AddScoped<IQuestionServiceForAdmin, QuestionService>();
            services.AddScoped<IQuestionOptionServiceForAdmin, QuestionOptionService>();
            services.AddScoped<PlacementEngine>();
            services.AddScoped<LevelSkipEngine>();
            services.AddScoped<QuizRules>();
            services.AddScoped<ILevelSkipService, LevelSkipService>();
            services.AddScoped<Shared.Assessment.ILessonQuizGate, LessonQuizGateService>();
            services.AddScoped<Shared.Assessment.ILearnerAssessmentInsight, LearnerAssessmentInsightService>();
            services.AddScoped<AiRequestBuilder>();
            services.AddScoped<IEssayEvaluationService, EssayEvaluationService>();
            services.AddScoped<IHintService, HintService>();
            services.AddScoped<IAdaptivePlacementService, AdaptivePlacementService>();
            services.AddScoped<ICategoryService, CategoryService>();
            services.AddScoped<ITopicService, TopicService>();

            return services;
        }
    }
}
