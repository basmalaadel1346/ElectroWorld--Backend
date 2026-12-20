using ContentBL.Import;
using ContentBL.Interfaces;
using ContentBL.Services;
using ContentDA;
using ContentDA.Context;
using ContentDA.Interfaces;
using ContentDA.Repositories;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace ContentBL;

public static class ContentModule
{
    public static IServiceCollection AddContentModule(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<ContentDbContext>(options =>
            options.UseSqlServer(configuration.GetConnectionString("DefaultConnection")));

        services.AddScoped<IContentTypeRepository, ContentTypeRepository>();
        services.AddScoped<ILevelRepository, LevelRepository>();
        services.AddScoped<ILessonRepository, LessonRepository>();
        services.AddScoped<ILessonContentRepository, LessonContentRepository>();
        services.AddScoped<ILearningProgressRepository, LearningProgressRepository>();
        services.AddScoped<ITrackRepository, TrackRepository>();
        services.AddScoped<ILearnerEnrollmentRepository, LearnerEnrollmentRepository>();
        services.AddScoped<IChapterCompletionRepository, ChapterCompletionRepository>();
        services.AddScoped<IReferenceRepository, ReferenceRepository>();

        // Who may manage what (Platform admin / University admin), and the university
        // structure's admin and student services (migration 011).
        services.AddScoped<ContentAccess>();
        // The same rule for other modules: Assessment asks it before a University admin
        // touches a lesson or level quiz.
        services.AddScoped<Shared.Content.IContentScope, ContentScopeService>();
        // The lesson padlock for other modules: Assessment asks it before it serves or starts
        // a locked lesson's quiz. The rule stays Content's own (LearningProgressService).
        services.AddScoped<Shared.Content.ILessonUnlockGate, LessonUnlockGateService>();
        services.AddScoped<LevelLadderService>();
        services.AddScoped<Shared.Content.ILevelUnlockGate, LevelGateService>();
        services.AddScoped<AcademicAdminService>();
        services.AddScoped<AcademicCatalogService>();
        services.AddScoped<IUnitOfWork, UnitOfWork>();

        services.AddScoped<IContentTypeService, ContentTypeService>();
        services.AddScoped<ILevelService, LevelService>();
        services.AddScoped<ILessonService, LessonService>();
        services.AddScoped<ILessonContentService, LessonContentService>();
        services.AddScoped<ILearningProgressService, LearningProgressService>();
        services.AddScoped<TrackService>();
        services.AddScoped<ITrackService>(sp => sp.GetRequiredService<TrackService>());
        services.AddScoped<Shared.Content.ILearnerEnrollment>(sp => sp.GetRequiredService<TrackService>());
        // Called by the Users module when an account type changes (migration 013).
        services.AddScoped<Shared.Content.ILearnerTypeTransition, LearnerTypeTransitionService>();
        services.AddScoped<ChapterService>();
        services.AddScoped<IChapterService>(sp => sp.GetRequiredService<ChapterService>());
        services.AddScoped<Shared.Content.IChapterProgress>(sp => sp.GetRequiredService<ChapterService>());
        // Uploaded files live under a private root and are served only to signed-in users
        // (spec phase 1: "files behind login"). See MediaStorage.
        services.Configure<MediaStorageSettings>(configuration.GetSection(MediaStorageSettings.SectionName));
        services.AddSingleton<MediaStorage>();
        services.AddScoped<IImageStorageService, LocalImageStorageService>();
        // Lesson images are served only to whoever may open the lesson (drafts never leak by URL).
        services.AddScoped<LessonMediaAccess>();
        services.AddScoped<LessonAvailabilityService>();
        services.AddScoped<Shared.Content.ILessonAvailability>(sp => sp.GetRequiredService<LessonAvailabilityService>());
        services.AddScoped<Shared.Content.ILessonProgressWriter>(sp => sp.GetRequiredService<LessonAvailabilityService>());
        services.AddScoped<Shared.Content.ILearnerProgressReader>(sp => sp.GetRequiredService<LessonAvailabilityService>());
        services.AddScoped<Shared.Content.ILessonMaterial>(sp => sp.GetRequiredService<LessonAvailabilityService>());
        services.AddScoped<Shared.Content.ILevelCatalog, LevelCatalogService>();
        services.AddScoped<Shared.Content.IMediaContentReader, LocalMediaContentReader>();

        // Content import (spec 5.2): upload → background processing → preview → approve as Drafts.
        services.Configure<ImportSettings>(configuration.GetSection(ImportSettings.SectionName));
        services.AddScoped<ImportMatcher>();
        services.AddScoped<ImportApprover>();
        services.AddScoped<ImportService>();
        services.AddScoped<ImportProcessor>();
        services.AddScoped<ImportUploadService>();

        // Google Drive folders as an import source: the platform's service account (read-only,
        // only what admins share with it), "Sign in with Google" to prove folder ownership,
        // the background fetch, and the periodic sync.
        services.Configure<ContentBL.Drive.DriveSettings>(configuration.GetSection(ContentBL.Drive.DriveSettings.SectionName));
        services.TryAddSingleton<ContentBL.Drive.IDriveClient, ContentBL.Drive.GoogleDriveClient>();
        services.TryAddSingleton<ContentBL.Drive.IGoogleIdentityVerifier, ContentBL.Drive.GoogleIdentityVerifier>();
        services.AddScoped<ContentBL.Drive.DriveSourceService>();
        services.AddScoped<ContentBL.Drive.DriveFetcher>();
        services.AddScoped<ContentBL.Drive.ILearnerNotifierForDrive, ContentBL.Drive.DriveChangeNotifier>();

        // OCR and generated questions come from the AI integration when it is registered
        // (it registers the real implementation after this); without it, there are none.
        services.TryAddScoped<Shared.Content.IImportAiServices>(_ => Shared.Content.NullImportAiServices.Instance);
        return services;
    }
}
