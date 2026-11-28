using ContentBL.DTOs;
using ContentBL.Interfaces;
using ContentDA.Entities;
using ContentDA.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Common.Results;
using Shared.Content;
using Shared.Users;

namespace ContentBL.Services;

/// <summary>
/// Home screen and learner progression tracks.
///
/// Why tracks exist: the platform serves two distinct audiences that share only the domain
/// subject matter. A 9-year-old child follows a single gamified path; a university student
/// enrolled in Circuits 1 follows a course syllabus and may concurrently take Logic 1 in the
/// same term with no dependency between them. Before tracks were introduced, all learners shared
/// a single global level ladder — meaning placement testing evaluated children and university
/// students on the same scale, and adding 8 courses would have bloated the child's map to 40 levels.
/// </summary>
public class TrackService : ITrackService, ILearnerEnrollment
{
    private readonly ITrackRepository _tracks;
    private readonly ILearnerEnrollmentRepository _enrollments;
    private readonly ILevelRepository _levels;
    private readonly ILearnerAccount _accounts;
    private readonly IUnitOfWork _unitOfWork;
    private readonly ILogger<TrackService> _logger;

    public TrackService(
        ITrackRepository tracks,
        ILearnerEnrollmentRepository enrollments,
        ILevelRepository levels,
        ILearnerAccount accounts,
        IUnitOfWork unitOfWork,
        ILogger<TrackService> logger)
    {
        _tracks = tracks;
        _enrollments = enrollments;
        _levels = levels;
        _accounts = accounts;
        _unitOfWork = unitOfWork;
        _logger = logger;
    }

    public async Task<Result<LearnerTypeOptionsResponse>> GetOptionsAsync(
        Guid userId, CancellationToken ct = default)
    {
        // University subjects are chosen through the university journey
        // (api/academics), not from this list; drafts are nobody's to choose.
        var tracks = (await _tracks.GetAsync(isActive: true, ct: ct))
            .Where(t => t.UniversityId == null && t.Status == ContentStatuses.Published)
            .ToList();
        var enrollments = await _enrollments.GetAllAsync(userId, ct);
        var levelCounts = await LevelCountsAsync(userId, ct);

        // The account type is chosen once: after that, only its own option is offered.
        var accountType = await _accounts.GetAccountTypeAsync(userId, ct);

        // Only a current enrolment of the account's type counts. After an admin changed
        // the type, the old type's enrolment is normally no longer current anyway; if
        // that step failed, the screen must still ask for a choice, not show the old track.
        var current = enrollments.FirstOrDefault(e =>
            LearnerTypeTransitionRules.CountsAsCurrent(e.IsCurrent, e.LearnerType, accountType));

        var enrolledTrackIds = enrollments.Select(e => e.TrackId).ToHashSet();
        var currentTrackId = current?.TrackId;

        var options = LearnerTypeNames.All
            .Where(type => accountType is null || type == accountType)
            .Select(type => new LearnerTypeOptionResponse(
                LearnerType: type,
                Title: TitleFor(type),
                Description: DescriptionFor(type),
                // الطفل عنده مسار واحد فبيتحدد تلقائي؛ الطالب لازم يختار كورس.
                RequiresTrackChoice: type == LearnerTypeNames.UniversityStudent,
                Tracks: tracks
                    .Where(t => t.LearnerType == type)
                    .Select(t => ToTrackResponse(t, levelCounts, enrolledTrackIds, currentTrackId))
                    .ToList()))
            .ToList();

        return Result<LearnerTypeOptionsResponse>.Success(
            new LearnerTypeOptionsResponse(
                current is null ? null : ToEnrollmentResponse(current, levelCounts),
                options,
                accountType,
                TrackSelectionRequired: current is null));
    }

    public async Task<Result<LearnerEnrollmentResponse>> ChooseAsync(
        Guid userId, ChooseLearnerTypeRequest request, CancellationToken ct = default)
    {
        if (request is null)
            return Result<LearnerEnrollmentResponse>.Failure("البيانات المرسلة غير صحيحة");

        var learnerType = LearnerTypeNames.Normalize(request.LearnerType);

        if (learnerType is null)
            return Result<LearnerEnrollmentResponse>.Failure(
                $"نوع المتعلم غير صالح ({string.Join(" | ", LearnerTypeNames.All)})");

        var track = await ResolveTrackAsync(learnerType, request.TrackId, ct);

        if (!track.IsSuccess)
            return Result<LearnerEnrollmentResponse>.Failure(track.Error!);

        // The first choice fixes the account's type; a different one later is refused —
        // only Support (a Platform admin) changes it. Parents and admins have no account
        // type and keep enrolling as before.
        var choice = await _accounts.ChooseAsync(userId, learnerType, ct);

        if (choice.Outcome == AccountTypeOutcomes.AlreadyOther)
            return Result<LearnerEnrollmentResponse>.Failure(choice.Message!, ResultCodes.Conflict);

        if (choice.Outcome is AccountTypeOutcomes.AgeNotAllowed or AccountTypeOutcomes.NotFound)
            return Result<LearnerEnrollmentResponse>.Failure(choice.Message!);

        return await EnrolAsync(userId, learnerType, track.Value!, ct);
    }

    public async Task<Result<List<LearnerEnrollmentResponse>>> GetMyEnrollmentsAsync(
        Guid userId, CancellationToken ct = default)
    {
        var enrollments = await _enrollments.GetAllAsync(userId, ct);
        var levelCounts = await LevelCountsAsync(userId, ct);
        var accountType = await _accounts.GetAccountTypeAsync(userId, ct);

        // Every enrolment is listed — nothing is hidden or lost after a type change — but
        // one of the other type is never reported as current (see GetOptionsAsync).
        return Result<List<LearnerEnrollmentResponse>>.Success(
            enrollments
                .Select(e => ToEnrollmentResponse(e, levelCounts,
                    LearnerTypeTransitionRules.CountsAsCurrent(e.IsCurrent, e.LearnerType, accountType)))
                .OrderByDescending(e => e.IsCurrent)
                .ToList());
    }

    public async Task<Result<LearnerEnrollmentResponse>> SwitchAsync(
        Guid userId, int trackId, CancellationToken ct = default)
    {
        var existing = await _enrollments.GetAsync(userId, trackId, ct);

        if (existing is null)
            return Result<LearnerEnrollmentResponse>.Failure(
                "مش مسجّل في المسار ده. اختاره من شاشة البداية الأول.");

        // An old enrolment of the other type stays on record, but switching to it would
        // undo the account type: a university student back on the kids ladder. Only a
        // Platform admin changes the type; the learner chooses a track of their own type.
        var accountType = await _accounts.GetAccountTypeAsync(userId, ct);

        if (accountType is not null && !string.Equals(existing.LearnerType, accountType, StringComparison.OrdinalIgnoreCase))
            return Result<LearnerEnrollmentResponse>.Failure(
                "المسار ده لنوع حساب تاني، فمينفعش يتفتح من حسابك. اختار مسار من شاشة البداية.",
                ResultCodes.Conflict);

        return await EnrolAsync(userId, existing.LearnerType, existing.Track, ct);
    }

    /// <summary>
    /// Sets the active track and creates an enrollment if one does not already exist.
    ///
    /// Performed in a single save: the previous active flag is cleared and the new one is set
    /// atomically so the filtered unique index (at most one active track per learner) never
    /// observes an intermediate state with two active tracks or none.
    /// </summary>
    private async Task<Result<LearnerEnrollmentResponse>> EnrolAsync(
        Guid userId, string learnerType, Track track, CancellationToken ct)
    {
        var all = await _enrollments.GetAllAsync(userId, ct);
        var now = DateTime.UtcNow;

        var target = all.FirstOrDefault(e => e.TrackId == track.Id);

        // same enrollment not changed.
        if (target is not null && target.IsCurrent)
            return Result<LearnerEnrollmentResponse>.Success(
                ToEnrollmentResponse(target, await LevelCountsAsync(userId, ct)));

        foreach (var enrollment in all.Where(e => e.IsCurrent))
        {
            enrollment.IsCurrent = false;
            enrollment.UpdatedAt = now;
        }

        if (target is null)
        {
            target = new LearnerEnrollment
            {
                UserId = userId,
                LearnerType = learnerType,
                TrackId = track.Id,
                IsCurrent = true,
                EnrolledAt = now,
                UpdatedAt = now
            };

            await _enrollments.AddAsync(target, ct);
        }
        else
        {
            target.IsCurrent = true;
            target.UpdatedAt = now;
        }

        try
        {
            await _unitOfWork.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex)
        {
            // Either two concurrent requests collided, or the track was deleted between read and write.
            // Nothing was persisted, so a retry will succeed cleanly.
            _logger.LogWarning(ex,
                "Enrolling user {UserId} in track {TrackId} lost a race or hit a constraint.",
                userId, track.Id);

            return Result<LearnerEnrollmentResponse>.Failure(
                "تعذّر حفظ الاختيار بسبب طلب متزامن، برجاء إعادة المحاولة");
        }

        // The track this enrolment points at, for the response's title.
        target.Track = track;

        return Result<LearnerEnrollmentResponse>.Success(
            ToEnrollmentResponse(target, await LevelCountsAsync(userId, ct)));
    }

    /// <summary>
    /// Resolves the learner's selection into a concrete track.
    ///
    /// A child learner is never prompted "which course?" when only one active track exists —
    /// that choice is redundant, so the sole active track is selected automatically. A university
    /// student must explicitly select a track by name.
    /// </summary>
    private async Task<Result<Track>> ResolveTrackAsync(
        string learnerType, int? trackId, CancellationToken ct)
    {
        if (trackId is int id)
        {
            var track = await _tracks.GetByIdAsync(id, ct);

            if (track is null)
                return Result<Track>.Failure("المسار المحدد غير موجود");

            if (!track.IsActive)
                return Result<Track>.Failure("المسار المحدد غير متاح للتسجيل حاليًا");

            // The track must match the learner's selected persona: a child cannot enroll in Circuits 1.
            if (track.LearnerType != learnerType)
            return Result<Track>.Failure("المسار المحدد لا يتوافق مع نوع المتعلم");

            // University subjects are selected through the academic hierarchy (University -> Faculty -> Year -> Subject -> Reference).

            if (track.UniversityId is not null)
                return Result<Track>.Failure("مواد الجامعات بتتختار من PUT /api/academics/me/subjects/{id}");

            if (track.Status != ContentStatuses.Published)
                return Result<Track>.Failure("المسار المحدد غير متاح للتسجيل حاليًا");

            return Result<Track>.Success(track);
        }

        var candidates = (await _tracks.GetAsync(learnerType, isActive: true, ct))
            .Where(t => t.UniversityId == null && t.Status == ContentStatuses.Published)
            .ToList();

        return candidates.Count switch
        {
            0 => Result<Track>.Failure("لا توجد مسارات متاحة لنوع المتعلم ده حاليًا"),
            1 => Result<Track>.Success(candidates[0]),
            _ => Result<Track>.Failure("لازم تختار الكورس")
        };
    }

    // ---- ILearnerEnrollment: Queried by the Assessment module ----
    public async Task<LearnerEnrollmentSummary?> GetCurrentAsync(
        Guid userId, CancellationToken cancellationToken = default)
    {
        var enrollment = await _enrollments.GetCurrentAsync(userId, cancellationToken);

        if (enrollment is null)
            return null;

        // Placement, the tutor, and the AI context all start here: a current enrollment belonging
        // to the other account type is treated as "no track yet", never a track to place or teach in.
        var accountType = await _accounts.GetAccountTypeAsync(userId, cancellationToken);

        return LearnerTypeTransitionRules.CountsAsCurrent(enrollment.IsCurrent, enrollment.LearnerType, accountType)
            ? new LearnerEnrollmentSummary(
                enrollment.TrackId, enrollment.Track.Code, enrollment.Track.Title, enrollment.LearnerType)
            : null;
    }

    /// <summary>
    /// Returns the level count per track in a single query. Displayed on the selection screen
    /// (e.g., "12 levels") so students can gauge course scope before enrolling.
    /// </summary>
    private async Task<Dictionary<int, int>> LevelCountsAsync(Guid userId, CancellationToken ct)
    {
        // Visible chapters only: a level with nothing but drafts is not "a level" to a learner.
        // Counted as THIS learner sees them, so an archived chapter they finished is still in
        // the total next to their completed count, and one they never started is not.
        var levels = await _levels.GetVisibleAsync(userId, ct);

        return levels
            .Where(l => l.TrackId.HasValue)
            .GroupBy(l => l.TrackId!.Value)
            .ToDictionary(g => g.Key, g => g.Count());
    }

    private static TrackResponse ToTrackResponse(
        Track track,
        IReadOnlyDictionary<int, int> levelCounts,
        IReadOnlySet<int> enrolledTrackIds,
        int? currentTrackId) =>
        new(
            track.Id,
            track.Code,
            track.LearnerType,
            track.Title,
            track.Description,
            track.SortOrder,
            levelCounts.GetValueOrDefault(track.Id),
            enrolledTrackIds.Contains(track.Id),
            currentTrackId == track.Id);

    private static LearnerEnrollmentResponse ToEnrollmentResponse(
        LearnerEnrollment enrollment, IReadOnlyDictionary<int, int> levelCounts, bool? isCurrent = null) =>
        new(
            enrollment.TrackId,
            enrollment.Track.Code,
            enrollment.Track.Title,
            enrollment.LearnerType,
            isCurrent ?? enrollment.IsCurrent,
            enrollment.EnrolledAt,
            levelCounts.GetValueOrDefault(enrollment.TrackId));

    private static string TitleFor(string learnerType) => learnerType switch
    {
        LearnerTypeNames.UniversityStudent => "طالب جامعي",
        _ => "طفل"
    };

    private static string DescriptionFor(string learnerType) => learnerType switch
    {
        LearnerTypeNames.UniversityStudent =>
            "اختر الكورس اللي بتدرسه، وهنحدد مستواك فيه ونبدأ من المكان المناسب.",
        _ => "رحلة ملعّبة في عالم الكهرباء، مستوى ورا مستوى."
    };
}
