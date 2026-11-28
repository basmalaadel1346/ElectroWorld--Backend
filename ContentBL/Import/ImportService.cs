using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using ContentBL.DTOs;
using ContentBL.Services;
using ContentDA.Context;
using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Results;

namespace ContentBL.Import;

/// <summary>
/// The admin's side of importing (spec 5.2): upload → (background processing) → preview
/// and edit → approve as Drafts. The processing in between is <see cref="ImportProcessor"/>.
///
/// Scope: a University admin imports into, sees and approves only their own university's
/// imports; an import into the kids track is the Platform admin's alone. Anything else
/// reads as NotFound.
///
/// Nothing an import does is visible to a student until an admin publishes it: approval
/// creates Draft subjects, Draft references, chapters with Draft lessons, and inactive
/// quizzes of inactive questions.
/// </summary>
public sealed class ImportService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly ContentDbContext _db;
    private readonly ContentAccess _access;
    private readonly MediaStorage _storage;
    private readonly ImportMatcher _matcher;
    private readonly ImportApprover _approver;
    private readonly ImportSettings _settings;
    private readonly ILogger<ImportService> _logger;

    public ImportService(
        ContentDbContext db,
        ContentAccess access,
        MediaStorage storage,
        ImportMatcher matcher,
        ImportApprover approver,
        IOptions<ImportSettings> settings,
        ILogger<ImportService> logger)
    {
        _db = db;
        _access = access;
        _storage = storage;
        _matcher = matcher;
        _approver = approver;
        _settings = settings.Value;
        _logger = logger;
    }

    // ================================================================== upload

    /// <summary>
    /// Steps 1–2: accepts the files, checks them (size, count, type from content, ZIP
    /// safety), stores the PDFs under the private media root and queues the job. Returns
    /// at once; processing runs in the background and announces itself.
    /// </summary>
    public async Task<Result<ImportJobResponse>> CreateAsync(
        CreateImportRequest request, IReadOnlyList<UploadedFile> files, ContentActor actor, CancellationToken ct)
    {
        if (!request.AcknowledgeRights)
            return Result<ImportJobResponse>.Failure("لازم تأكد إن عندك حق استخدام المحتوى ده قبل الرفع (acknowledgeRights)");

        if (files.Count == 0)
            return Result<ImportJobResponse>.Failure("مفيش ملفات مرفوعة");

        var scope = await _access.ScopeAsync(actor, ct);

        var (targetError, universityId) = await ValidateTargetAsync(request, scope, ct);
        if (targetError is not null)
            return Result<ImportJobResponse>.Failure(targetError, ResultCodes.NotFound);

        // An Archived university is closed to new content — imports included.
        if (universityId is int target
            && await _db.Universities.AnyAsync(u => u.Id == target && u.Status == UniversityStatuses.Archived, ct))
            return Result<ImportJobResponse>.Failure("الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول", ResultCodes.Conflict);

        if (files.Count > _settings.EffectiveMaxFiles)
            return Result<ImportJobResponse>.Failure($"عدد الملفات أكبر من المسموح ({_settings.EffectiveMaxFiles})");

        var total = files.Sum(f => f.Length);
        if (total > _settings.MaxUploadBytes)
            return Result<ImportJobResponse>.Failure($"حجم الرفع أكبر من المسموح ({_settings.MaxUploadMegabytes} ميجا)");

        var folder = $"{MediaStorage.OriginalsFolder}/{Guid.NewGuid():N}";
        var stored = new List<ImportFile>();
        string sourceKind;

        try
        {
            if (files.Count == 1 && await SniffAsync(files[0]) == UploadInspector.ZipType)
            {
                sourceKind = "zip";
                stored.AddRange(await ExtractZipAsync(files[0], folder, ct));
            }
            else
            {
                sourceKind = files.Count == 1 ? "pdf" : "folder";

                foreach (var file in files)
                    stored.Add(await StoreAsync(file, folder, ct));
            }
        }
        catch (InvalidDataException ex)
        {
            DeleteFolder(folder);
            return Result<ImportJobResponse>.Failure(ex.Message);
        }

        if (stored.All(f => f.Status != ImportFileStatuses.Pending))
        {
            DeleteFolder(folder);
            return Result<ImportJobResponse>.Failure("مفيش ولا ملف PDF صالح في الرفع ده");
        }

        foreach (var file in stored.Where(f => f.Status == ImportFileStatuses.Pending))
            ApplyDefaults(file, request);

        var now = DateTime.UtcNow;

        var job = new ImportJob
        {
            Status = ImportJobStatuses.Queued,
            SourceKind = sourceKind,
            OriginalName = Clip(files.Count == 1 ? files[0].RelativePath : $"{files.Count} files", 300),
            // From the subject when the admin chose one: the import is then visible to
            // exactly the admins who can see that subject.
            UniversityId = universityId,
            FacultyId = request.FacultyId,
            StudyYearId = request.StudyYearId,
            DepartmentId = request.DepartmentId,
            TrackId = request.TrackId,
            ChapterCount = request.ChapterCount is int c ? Math.Clamp(c, 1, 200) : null,
            LessonPages = Math.Clamp(request.LessonPages ?? 4, 1, 50),
            ExtractImages = request.ExtractImages,
            GenerateQuestions = request.GenerateQuestions,
            TotalBytes = total,
            FileCount = stored.Count,
            RightsAcknowledgedAt = now,
            CreatedByUserId = actor.UserId,
            CreatedAt = now,
            UpdatedAt = now,
            Files = stored
        };

        _db.ImportJobs.Add(job);
        await _db.SaveChangesAsync(ct);

        _logger.LogInformation(
            "Import {ImportId} queued by {UserId}: {Files} file(s), {Bytes} bytes; rights acknowledged.",
            job.Id, actor.UserId, job.FileCount, job.TotalBytes);

        return Result<ImportJobResponse>.Success(await DescribeAsync(job.Id, ct));
    }

    // ================================================================== read

    public async Task<Result<List<ImportJobSummary>>> ListAsync(ContentActor actor, string? status, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        var rows = await Scoped(scope)
            .Where(j => status == null || j.Status == status)
            .OrderByDescending(j => j.CreatedAt)
            .Take(200)
            .Select(j => new ImportJobSummary(j.Id, j.Status, j.SourceKind, j.OriginalName, j.FileCount, j.TotalBytes,
                j.UniversityId, j.TrackId, j.CreatedAt, j.CompletedAt, j.ApprovedAt, j.Error))
            .ToListAsync(ct);

        return Result<List<ImportJobSummary>>.Success(rows);
    }

    public async Task<Result<ImportJobResponse>> GetAsync(int id, ContentActor actor, CancellationToken ct)
    {
        if (await FindAsync(id, actor, ct) is null)
            return NotFound<ImportJobResponse>();

        return Result<ImportJobResponse>.Success(await DescribeAsync(id, ct));
    }

    /// <param name="unanswered">Only draft questions with no correct answer yet — what blocks activation.</param>
    /// <param name="origin">Printed | Generated, or null for both.</param>
    public async Task<Result<List<ImportQuestionResponse>>> GetQuestionsAsync(
        int id, int? fileId, ContentActor actor, CancellationToken ct, bool unanswered = false, string? origin = null)
    {
        if (await FindAsync(id, actor, ct) is null)
            return NotFound<List<ImportQuestionResponse>>();

        var rows = await _db.ImportQuestions.AsNoTracking()
            .Where(q => q.File.ImportJobId == id && (fileId == null || q.ImportFileId == fileId))
            .Where(q => !unanswered || (q.Status == ImportQuestionStatuses.Draft && q.CorrectIndex == null))
            .Where(q => origin == null || q.Origin == origin)
            .OrderBy(q => q.ImportFileId).ThenBy(q => q.PageNumber).ThenBy(q => q.Id)
            .ToListAsync(ct);

        return Result<List<ImportQuestionResponse>>.Success(rows.Select(ToQuestion).ToList());
    }

    /// <summary>One page of the original — its text and word boxes — for the split-screen review.</summary>
    public async Task<Result<ImportPageResponse>> GetPageAsync(int id, int fileId, int page, ContentActor actor, CancellationToken ct)
    {
        var file = await FindFileAsync(id, fileId, actor, ct);
        if (file is null)
            return NotFound<ImportPageResponse>();

        var text = await _db.ImportPages.AsNoTracking()
            .FirstOrDefaultAsync(p => p.ImportFileId == fileId && p.PageNumber == page, ct);

        if (text is null)
            return Result<ImportPageResponse>.Failure("الصفحة غير موجودة", ResultCodes.NotFound);

        var words = new List<ImportPageWord>();
        double width = 0, height = 0;

        if (file.StoredPath is not null && _storage.Resolve(file.StoredPath) is { } path && File.Exists(path))
        {
            try
            {
                var layout = PdfReader.Words(path, page);
                width = layout.Width;
                height = layout.Height;
                words = layout.Words.Select(w => new ImportPageWord(w.Text, w.X, w.Y, w.Width, w.Height)).ToList();
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // The text is still worth showing without the boxes.
                _logger.LogWarning(ex, "Could not read word boxes of page {Page} of import file {FileId}.", page, fileId);
            }
        }

        return Result<ImportPageResponse>.Success(new ImportPageResponse(
            fileId, page, file.PageCount ?? 0, text.Text, text.IsScanned, width, height, words, text.TextSource, text.OcrProvider));
    }

    /// <summary>The original PDF, for the admin only — never under /uploads, never to a student.</summary>
    public async Task<Result<(string Path, string Name)>> GetOriginalAsync(int id, int fileId, ContentActor actor, CancellationToken ct)
    {
        var file = await FindFileAsync(id, fileId, actor, ct);

        if (file?.StoredPath is null || _storage.Resolve(file.StoredPath) is not { } path || !File.Exists(path))
            return Result<(string, string)>.Failure("الملف غير موجود", ResultCodes.NotFound);

        return Result<(string, string)>.Success((path, Path.GetFileName(file.RelativePath)));
    }

    /// <summary>
    /// The split-screen for an approved lesson: its blocks with the page each came from,
    /// and the file and page range to open on the other side. Works for any lesson; one
    /// that was not imported simply has no file.
    /// </summary>
    public async Task<Result<LessonSourceResponse>> GetLessonSourceAsync(int lessonId, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);

        if (!await _access.CanManageLessonAsync(scope, lessonId, ct))
            return Result<LessonSourceResponse>.Failure("الدرس غير موجود", ResultCodes.NotFound);

        var lesson = await _db.Lessons.AsNoTracking()
            .Where(l => l.Id == lessonId)
            .Select(l => new { l.Id, l.SourceFileId, l.SourceStartPage, l.SourceEndPage })
            .FirstAsync(ct);

        var file = lesson.SourceFileId is int fileId
            ? await _db.ImportFiles.AsNoTracking()
                .Where(f => f.Id == fileId)
                .Select(f => new { f.Id, f.ImportJobId, f.RelativePath })
                .FirstOrDefaultAsync(ct)
            : null;

        var blocks = await _db.LessonContents.AsNoTracking()
            .Where(c => c.LessonId == lessonId)
            .OrderBy(c => c.SortOrder)
            .Select(c => new LessonSourceBlock(c.Id, c.ContentType.Name, c.Content, c.MediaUrl, c.SourcePage))
            .ToListAsync(ct);

        return Result<LessonSourceResponse>.Success(new LessonSourceResponse(
            lesson.Id, file?.ImportJobId, file?.Id, file is null ? null : Path.GetFileName(file.RelativePath),
            lesson.SourceStartPage, lesson.SourceEndPage, blocks));
    }

    // ================================================================== edit (step 8)

    public async Task<Result<ImportJobResponse>> UpdateFileAsync(
        int id, int fileId, UpdateImportFileRequest request, ContentActor actor, CancellationToken ct)
    {
        var (job, error) = await EditableAsync(id, actor, ct);
        if (job is null)
            return error!;

        var file = await _db.ImportFiles.FirstOrDefaultAsync(f => f.Id == fileId && f.ImportJobId == id, ct);
        if (file is null)
            return NotFound<ImportJobResponse>();

        if (request.SourceType is not null && ReferenceSourceTypes.Normalize(request.SourceType) is null)
            return Result<ImportJobResponse>.Failure("نوع المرجع لازم يكون book أو slides أو section");

        if (request.InstructorRole is not null && InstructorRoles.Normalize(request.InstructorRole) is null)
            return Result<ImportJobResponse>.Failure("دور المحاضر لازم يكون Doctor أو TA");

        file.SubjectTitle = Clean(request.SubjectTitle, 200) ?? file.SubjectTitle;
        file.SourceType = ReferenceSourceTypes.Normalize(request.SourceType) ?? file.SourceType;
        file.ReferenceTitle = Clean(request.ReferenceTitle, 300) ?? file.ReferenceTitle;
        file.AcademicYear = request.AcademicYear ?? file.AcademicYear;
        file.InstructorName = Clean(request.InstructorName, 150) ?? file.InstructorName;
        file.InstructorRole = InstructorRoles.Normalize(request.InstructorRole) ?? file.InstructorRole;

        await RematchAsync(job, file, ct);
        await TouchAsync(job, ct);

        return Result<ImportJobResponse>.Success(await DescribeAsync(id, ct));
    }

    /// <summary>Rename, move pages, or point a chapter at an existing chapter of the subject.</summary>
    public async Task<Result<ImportJobResponse>> UpdateChapterAsync(
        int id, int chapterId, UpdateImportChapterRequest request, ContentActor actor, CancellationToken ct)
    {
        var (job, error) = await EditableAsync(id, actor, ct);
        if (job is null)
            return error!;

        var chapter = await _db.ImportChapters.Include(c => c.File)
            .FirstOrDefaultAsync(c => c.Id == chapterId && c.File.ImportJobId == id, ct);

        if (chapter is null)
            return NotFound<ImportJobResponse>();

        if (string.IsNullOrWhiteSpace(request.Title))
            return Result<ImportJobResponse>.Failure("اسم الشابتر مطلوب");

        if (request.StartPage < 1 || request.EndPage < request.StartPage || request.EndPage > (chapter.File.PageCount ?? 0))
            return Result<ImportJobResponse>.Failure("نطاق الصفحات غير صحيح");

        var siblings = await _db.ImportChapters
            .Where(c => c.ImportFileId == chapter.ImportFileId && c.Id != chapterId)
            .ToListAsync(ct);

        if (siblings.Any(c => c.StartPage <= request.EndPage && request.StartPage <= c.EndPage))
            return Result<ImportJobResponse>.Failure("الصفحات دي داخلة في شابتر تاني");

        if (request.LevelId is int levelId)
        {
            var subjectId = chapter.File.MatchedTrackId ?? job.TrackId;

            if (subjectId is null || !await _db.Levels.AnyAsync(l => l.Id == levelId && l.TrackId == subjectId, ct))
                return Result<ImportJobResponse>.Failure("الشابتر المختار مش تابع لنفس المادة");

            chapter.MatchedLevelId = levelId;
        }
        else if (request.ClearLevel)
        {
            chapter.MatchedLevelId = null;
        }

        chapter.Title = Clip(request.Title.Trim(), 200);
        chapter.StartPage = request.StartPage;
        chapter.EndPage = request.EndPage;

        await TouchAsync(job, ct);
        return Result<ImportJobResponse>.Success(await DescribeAsync(id, ct));
    }

    public async Task<Result<ImportJobResponse>> SplitChapterAsync(
        int id, int chapterId, SplitImportChapterRequest request, ContentActor actor, CancellationToken ct)
    {
        var (job, error) = await EditableAsync(id, actor, ct);
        if (job is null)
            return error!;

        var chapter = await _db.ImportChapters.Include(c => c.File)
            .FirstOrDefaultAsync(c => c.Id == chapterId && c.File.ImportJobId == id, ct);

        if (chapter is null)
            return NotFound<ImportJobResponse>();

        if (request.AtPage <= chapter.StartPage || request.AtPage > chapter.EndPage)
            return Result<ImportJobResponse>.Failure("صفحة التقسيم لازم تكون جوه الشابتر وبعد أول صفحة فيه");

        var later = await _db.ImportChapters
            .Where(c => c.ImportFileId == chapter.ImportFileId && c.SortOrder > chapter.SortOrder)
            .ToListAsync(ct);

        foreach (var c in later)
            c.SortOrder++;

        _db.ImportChapters.Add(new ImportChapter
        {
            ImportFileId = chapter.ImportFileId,
            Title = Clip(string.IsNullOrWhiteSpace(request.NewTitle) ? $"{chapter.Title} (2)" : request.NewTitle.Trim(), 200),
            StartPage = request.AtPage,
            EndPage = chapter.EndPage,
            SortOrder = chapter.SortOrder + 1
        });

        chapter.EndPage = request.AtPage - 1;

        await TouchAsync(job, ct);
        return Result<ImportJobResponse>.Success(await DescribeAsync(id, ct));
    }

    /// <summary>Merges chapters of one file that are next to each other in order.</summary>
    public async Task<Result<ImportJobResponse>> MergeChaptersAsync(
        int id, MergeImportChaptersRequest request, ContentActor actor, CancellationToken ct)
    {
        var (job, error) = await EditableAsync(id, actor, ct);
        if (job is null)
            return error!;

        var ids = request.ChapterIds?.Distinct().ToList() ?? [];
        if (ids.Count < 2)
            return Result<ImportJobResponse>.Failure("اختار شابترين أو أكتر للدمج");

        var chapters = await _db.ImportChapters
            .Where(c => ids.Contains(c.Id) && c.File.ImportJobId == id)
            .OrderBy(c => c.SortOrder)
            .ToListAsync(ct);

        if (chapters.Count != ids.Count || chapters.Select(c => c.ImportFileId).Distinct().Count() != 1)
            return Result<ImportJobResponse>.Failure("الشابترات لازم تكون من نفس الملف");

        var fileChapters = await _db.ImportChapters
            .Where(c => c.ImportFileId == chapters[0].ImportFileId)
            .OrderBy(c => c.SortOrder)
            .Select(c => c.Id)
            .ToListAsync(ct);

        var first = fileChapters.IndexOf(chapters[0].Id);
        if (!fileChapters.Skip(first).Take(chapters.Count).SequenceEqual(chapters.Select(c => c.Id)))
            return Result<ImportJobResponse>.Failure("الشابترات لازم تكون جنب بعض في الترتيب");

        var keep = chapters[0];
        keep.StartPage = chapters.Min(c => c.StartPage);
        keep.EndPage = chapters.Max(c => c.EndPage);

        _db.ImportChapters.RemoveRange(chapters.Skip(1));

        await TouchAsync(job, ct);
        await RenumberAsync(keep.ImportFileId, ct);
        return Result<ImportJobResponse>.Success(await DescribeAsync(id, ct));
    }

    public async Task<Result<ImportJobResponse>> ReorderChaptersAsync(
        int id, int fileId, ReorderImportChaptersRequest request, ContentActor actor, CancellationToken ct)
    {
        var (job, error) = await EditableAsync(id, actor, ct);
        if (job is null)
            return error!;

        var chapters = await _db.ImportChapters
            .Where(c => c.ImportFileId == fileId && c.File.ImportJobId == id)
            .ToListAsync(ct);

        var validation = SortOrdering.Validate(request.OrderedIds ?? [], chapters.Select(c => c.Id).ToList());
        if (!validation.IsSuccess)
            return Result<ImportJobResponse>.Failure(validation.Error!);

        var positions = SortOrdering.Positions(request.OrderedIds!);
        foreach (var chapter in chapters)
            chapter.SortOrder = positions[chapter.Id];

        await TouchAsync(job, ct);
        return Result<ImportJobResponse>.Success(await DescribeAsync(id, ct));
    }

    /// <summary>Drops a chapter: its pages are not imported.</summary>
    public async Task<Result<ImportJobResponse>> DeleteChapterAsync(int id, int chapterId, ContentActor actor, CancellationToken ct)
    {
        var (job, error) = await EditableAsync(id, actor, ct);
        if (job is null)
            return error!;

        var chapter = await _db.ImportChapters.FirstOrDefaultAsync(c => c.Id == chapterId && c.File.ImportJobId == id, ct);
        if (chapter is null)
            return NotFound<ImportJobResponse>();

        _db.ImportChapters.Remove(chapter);
        await TouchAsync(job, ct);
        await RenumberAsync(chapter.ImportFileId, ct);

        return Result<ImportJobResponse>.Success(await DescribeAsync(id, ct));
    }

    /// <summary>Set a question's answer "next to the page", edit it, or discard it.</summary>
    public async Task<Result<ImportQuestionResponse>> UpdateQuestionAsync(
        int id, int questionId, UpdateImportQuestionRequest request, ContentActor actor, CancellationToken ct)
    {
        var (job, error) = await EditableAsync(id, actor, ct);
        if (job is null)
            return Result<ImportQuestionResponse>.Failure(error!.Error!, error.Code);

        var question = await _db.ImportQuestions.FirstOrDefaultAsync(q => q.Id == questionId && q.File.ImportJobId == id, ct);
        if (question is null)
            return Result<ImportQuestionResponse>.Failure("السؤال غير موجود", ResultCodes.NotFound);

        if (request.Text is not null)
        {
            if (string.IsNullOrWhiteSpace(request.Text))
                return Result<ImportQuestionResponse>.Failure("نص السؤال مطلوب");

            question.Text = Clip(request.Text.Trim(), 2000);
        }

        if (request.Options is not null)
        {
            var options = request.Options.Where(o => !string.IsNullOrWhiteSpace(o)).Select(o => Clip(o.Trim(), 500)).ToList();

            if (options.Count < 2 || options.Count > 6)
                return Result<ImportQuestionResponse>.Failure("لازم يكون فيه من 2 لـ 6 اختيارات");

            question.OptionsJson = JsonSerializer.Serialize(options, Json);

            if (question.CorrectIndex >= options.Count)
                question.CorrectIndex = null;
        }

        if (request.CorrectIndex is int correct)
        {
            var count = JsonSerializer.Deserialize<List<string>>(question.OptionsJson, Json)?.Count ?? 0;

            if (correct < 0 || correct >= count)
                return Result<ImportQuestionResponse>.Failure("رقم الإجابة الصحيحة خارج الاختيارات");

            question.CorrectIndex = correct;
            question.AnswerSource = ImportAnswerSources.Admin;
        }

        if (request.Discard is bool discard)
            question.Status = discard ? ImportQuestionStatuses.Discarded : ImportQuestionStatuses.Draft;

        await TouchAsync(job, ct);
        return Result<ImportQuestionResponse>.Success(ToQuestion(question));
    }

    // ================================================================== approve / cancel

    /// <summary>Steps 9: everything becomes Draft content. Only from ReadyForReview, once.</summary>
    public async Task<Result<ImportApprovalResponse>> ApproveAsync(int id, ContentActor actor, CancellationToken ct)
    {
        var job = await FindAsync(id, actor, ct);
        if (job is null)
            return Result<ImportApprovalResponse>.Failure("الاستيراد غير موجود", ResultCodes.NotFound);

        if (job.Status != ImportJobStatuses.ReadyForReview)
            return Result<ImportApprovalResponse>.Failure($"الاستيراد حالته {job.Status} ومينفعش يتوافق عليه", ResultCodes.Conflict);

        var scope = await _access.ScopeAsync(actor, ct);
        return await _approver.ApproveAsync(job.Id, scope, actor.UserId, ct);
    }

    /// <summary>
    /// Creates the quizzes an approval could not (the content was committed, the quiz step
    /// failed). Idempotent: nothing is ever created twice.
    /// </summary>
    public async Task<Result<ImportQuizRetryResult>> RetryQuizzesAsync(int id, ContentActor actor, CancellationToken ct)
    {
        var job = await FindAsync(id, actor, ct);
        if (job is null)
            return Result<ImportQuizRetryResult>.Failure("الاستيراد غير موجود", ResultCodes.NotFound);

        if (job.Status != ImportJobStatuses.Approved)
            return Result<ImportQuizRetryResult>.Failure("إعادة إنشاء الأسئلة بتكون بعد الموافقة بس", ResultCodes.Conflict);

        try
        {
            return Result<ImportQuizRetryResult>.Success(await _approver.RetryQuizzesAsync(id, ct));
        }
        catch (DbUpdateConcurrencyException)
        {
            // The automatic retry (or another admin) was saving this import at the same moment.
            // Nothing is lost — quiz writes are idempotent on the import key — so try again.
            return Result<ImportQuizRetryResult>.Failure("فيه محاولة تانية شغالة على نفس الاستيراد — جرّب كمان شوية", ResultCodes.Conflict);
        }
    }

    public async Task<Result<ImportJobResponse>> CancelAsync(int id, ContentActor actor, CancellationToken ct)
    {
        var job = await FindAsync(id, actor, ct);
        if (job is null)
            return NotFound<ImportJobResponse>();

        if (job.Status is ImportJobStatuses.Approved or ImportJobStatuses.Cancelled)
            return Result<ImportJobResponse>.Failure($"الاستيراد حالته {job.Status} بالفعل", ResultCodes.Conflict);

        var tracked = await _db.ImportJobs.Include(j => j.Files).FirstAsync(j => j.Id == id, ct);
        tracked.Status = ImportJobStatuses.Cancelled;
        tracked.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        // The originals are deleted with the import: nothing will ever point at them.
        foreach (var folder in tracked.Files.Where(f => f.StoredPath is not null)
                     .Select(f => f.StoredPath!.Split('/').Take(2))
                     .Select(parts => string.Join('/', parts))
                     .Distinct())
            DeleteFolder(folder);

        return Result<ImportJobResponse>.Success(await DescribeAsync(id, ct));
    }

    // ================================================================== helpers

    /// <summary>An error (reported as NotFound), or the university the import belongs to — null for the kids track.</summary>
    internal async Task<(string? Error, int? UniversityId)> ValidateTargetAsync(
        CreateImportRequest request, AdminScope scope, CancellationToken ct)
    {
        if (request.TrackId is int trackId)
        {
            var track = await _db.Tracks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == trackId, ct);

            // The kids track (no university) is the Platform admin's — Covers(null) says so.
            if (track is null || !scope.Covers(track.UniversityId))
                return ("المادة المحددة غير موجودة", null);

            if (track.UniversityId is null && track.LearnerType != LearnerTypes.Child)
                return ("الاستيراد بيكون لمادة جامعة أو لمسار الأطفال بس", null);

            return (null, track.UniversityId);
        }

        if (request.UniversityId is not int universityId)
            return ("حدد الجامعة (أو المادة) اللي هيتم الاستيراد ليها", null);

        if (!scope.Covers(universityId) || !await _db.Universities.AnyAsync(u => u.Id == universityId, ct))
            return ("الجامعة غير موجودة", null);

        if (request.FacultyId is int facultyId
            && !await _db.Faculties.AnyAsync(f => f.Id == facultyId && f.UniversityId == universityId, ct))
            return ("الكلية مش تابعة للجامعة دي", null);

        if (request.StudyYearId is int yearId
            && !await _db.StudyYears.AnyAsync(y => y.Id == yearId && y.Faculty.UniversityId == universityId
                                                && (request.FacultyId == null || y.FacultyId == request.FacultyId), ct))
            return ("السنة مش تابعة للكلية دي", null);

        if (request.DepartmentId is int departmentId
            && !await _db.Departments.AnyAsync(d => d.Id == departmentId && d.StudyYearId == request.StudyYearId, ct))
            return ("القسم مش تابع للسنة دي", null);

        return (null, universityId);
    }

    private static async Task<string?> SniffAsync(UploadedFile file)
    {
        var head = new byte[8];
        var read = await file.Content.ReadAsync(head);

        if (file.Content.CanSeek)
            file.Content.Seek(0, SeekOrigin.Begin);

        return UploadInspector.Sniff(head.AsSpan(0, read));
    }

    private async Task<ImportFile> StoreAsync(UploadedFile upload, string folder, CancellationToken ct)
    {
        var relative = UploadInspector.SafeRelativePath(upload.RelativePath)
            ?? throw new InvalidDataException("فيه ملف مساره غير آمن، فالرفع اترفض بالكامل");

        var type = await SniffAsync(upload);

        if (type != UploadInspector.PdfType)
            return Skipped(relative, upload.Length, type == UploadInspector.ZipType
                ? "ملف ZIP جوه فولدر مش مدعوم — ارفعه لوحده"
                : "مش ملف PDF (النوع اتحدد من محتوى الملف)");

        return await WriteAsync(upload.Content, relative, upload.Length, folder, ct);
    }

    private async Task<List<ImportFile>> ExtractZipAsync(UploadedFile upload, string folder, CancellationToken ct)
    {
        var result = new List<ImportFile>();
        using var zip = new ZipArchive(upload.Content, ZipArchiveMode.Read, leaveOpen: true);

        var entries = UploadInspector.InspectZip(zip, _settings);
        long budget = _settings.MaxUncompressedBytes;

        foreach (var entry in entries)
        {
            var relative = UploadInspector.SafeRelativePath(entry.FullName)!;

            await using var probe = entry.Open();
            var head = new byte[8];
            var read = await probe.ReadAsync(head, ct);

            if (UploadInspector.Sniff(head.AsSpan(0, read)) != UploadInspector.PdfType)
            {
                result.Add(Skipped(relative, entry.Length, "مش ملف PDF (النوع اتحدد من محتوى الملف)"));
                continue;
            }

            await using var content = entry.Open();
            var file = await WriteAsync(content, relative, entry.Length, folder, ct, budget);
            budget -= file.SizeBytes;
            result.Add(file);
        }

        return result;
    }

    /// <summary>
    /// Copies a file under the private root, hashing it on the way, and never past the
    /// byte budget — a ZIP's directory can lie about sizes; the copy cannot.
    /// </summary>
    private async Task<ImportFile> WriteAsync(
        Stream content, string relative, long declaredLength, string folder, CancellationToken ct, long? budget = null)
    {
        // Stored under a generated name: two files may share a name in one folder upload,
        // and the path the admin sees (RelativePath) is kept separately anyway.
        var storedRelative = $"{folder}/{Guid.NewGuid():N}.pdf";
        var target = _storage.Resolve(storedRelative) ?? throw new InvalidDataException("مسار ملف غير آمن");

        Directory.CreateDirectory(Path.GetDirectoryName(target)!);

        var limit = Math.Min(budget ?? long.MaxValue, _settings.MaxUploadBytes);
        long written = 0;
        var buffer = new byte[81920];

        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);

        await using (var output = new FileStream(target, FileMode.CreateNew))
        {
            int n;
            while ((n = await content.ReadAsync(buffer, ct)) > 0)
            {
                written += n;

                if (written > limit)
                    throw new InvalidDataException("حجم الملفات بعد فك الضغط أكبر من المسموح");

                sha.AppendData(buffer, 0, n);
                await output.WriteAsync(buffer.AsMemory(0, n), ct);
            }
        }

        var placement = ImportPathParser.Parse(relative);

        return new ImportFile
        {
            RelativePath = Clip(relative, 500),
            StoredPath = storedRelative,
            SizeBytes = written,
            Sha256 = Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant(),
            MediaType = UploadInspector.PdfType,
            SubjectTitle = Clean(placement.SubjectTitle, 200),
            SourceType = placement.SourceType,
            ReferenceTitle = Clean(placement.ReferenceTitle, 300),
            AcademicYear = placement.AcademicYear,
            InstructorName = Clean(placement.InstructorName, 150),
            InstructorRole = placement.InstructorRole,
            Status = ImportFileStatuses.Pending
        };
    }

    private static ImportFile Skipped(string relative, long size, string reason) => new()
    {
        RelativePath = Clip(relative, 500),
        SizeBytes = Math.Max(0, size),
        Status = ImportFileStatuses.Skipped,
        Error = reason
    };

    /// <summary>The form's defaults fill whatever the folder path did not say.</summary>
    /// <summary>
    /// A file waiting to be fetched (Drive): its placement read from its path, with the
    /// form's defaults for whatever the path does not say — the same rules as an upload.
    /// </summary>
    internal static ImportFile PendingFile(string relative, CreateImportRequest request)
    {
        var placement = ImportPathParser.Parse(relative);

        var file = new ImportFile
        {
            RelativePath = Clip(relative, 500),
            SubjectTitle = Clean(placement.SubjectTitle, 200),
            SourceType = placement.SourceType,
            ReferenceTitle = Clean(placement.ReferenceTitle, 300),
            AcademicYear = placement.AcademicYear,
            InstructorName = Clean(placement.InstructorName, 150),
            InstructorRole = placement.InstructorRole,
            Status = ImportFileStatuses.Pending
        };

        ApplyDefaults(file, request);
        return file;
    }

    private static void ApplyDefaults(ImportFile file, CreateImportRequest request)
    {
        file.SubjectTitle ??= Clean(request.SubjectTitle, 200);
        file.SourceType ??= ReferenceSourceTypes.Normalize(request.SourceType);
        file.AcademicYear ??= request.AcademicYear;
        file.InstructorName ??= Clean(request.InstructorName, 150);
        file.InstructorRole ??= InstructorRoles.Normalize(request.InstructorRole);

        // A reference title from the form beats the file-name fallback the parser used.
        if (Clean(request.ReferenceTitle, 300) is { } title && file.ReferenceTitle == Path.GetFileNameWithoutExtension(file.RelativePath))
            file.ReferenceTitle = title;
    }

    private IQueryable<ImportJob> Scoped(AdminScope scope) =>
        _db.ImportJobs.AsNoTracking().Where(j =>
            scope.IsPlatformAdmin
            || (j.UniversityId != null && scope.UniversityIds.Contains(j.UniversityId.Value)));

    private async Task<ImportJob?> FindAsync(int id, ContentActor actor, CancellationToken ct)
    {
        var scope = await _access.ScopeAsync(actor, ct);
        return scope.IsAdmin ? await Scoped(scope).FirstOrDefaultAsync(j => j.Id == id, ct) : null;
    }

    private async Task<ImportFile?> FindFileAsync(int id, int fileId, ContentActor actor, CancellationToken ct) =>
        await FindAsync(id, actor, ct) is null
            ? null
            : await _db.ImportFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == fileId && f.ImportJobId == id, ct);

    private async Task<(ImportJob? Job, Result<ImportJobResponse>? Error)> EditableAsync(int id, ContentActor actor, CancellationToken ct)
    {
        if (await FindAsync(id, actor, ct) is null)
            return (null, NotFound<ImportJobResponse>());

        var job = await _db.ImportJobs.FirstAsync(j => j.Id == id, ct);

        if (job.Status != ImportJobStatuses.ReadyForReview)
            return (null, Result<ImportJobResponse>.Failure("التعديل متاح بس والاستيراد جاهز للمراجعة", ResultCodes.Conflict));

        return (job, null);
    }

    private async Task RematchAsync(ImportJob job, ImportFile file, CancellationToken ct)
    {
        var target = await _matcher.ResolveTargetAsync(job, ImportPathParser.Parse(file.RelativePath), ct);
        file.MatchedTrackId = await _matcher.MatchSubjectAsync(job, target, file.SubjectTitle, ct);
        file.MatchedReferenceId = file.MatchedTrackId is int subjectId ? await _matcher.MatchReferenceAsync(subjectId, file, ct) : null;

        var chapters = await _db.ImportChapters.Where(c => c.ImportFileId == file.Id).ToListAsync(ct);

        if (file.MatchedTrackId is int matched)
            await _matcher.MatchChaptersAsync(matched, chapters, ct);
        else
            chapters.ForEach(c => c.MatchedLevelId = null);
    }

    private async Task RenumberAsync(int fileId, CancellationToken ct)
    {
        var chapters = await _db.ImportChapters.Where(c => c.ImportFileId == fileId).OrderBy(c => c.SortOrder).ToListAsync(ct);

        for (var i = 0; i < chapters.Count; i++)
            chapters[i].SortOrder = i + 1;

        await _db.SaveChangesAsync(ct);
    }

    private async Task TouchAsync(ImportJob job, CancellationToken ct)
    {
        job.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync(ct);
    }

    private async Task<ImportJobResponse> DescribeAsync(int id, CancellationToken ct)
    {
        var job = await _db.ImportJobs.AsNoTracking()
            .Include(j => j.Files).ThenInclude(f => f.Chapters)
            .FirstAsync(j => j.Id == id, ct);

        var questionStats = await _db.ImportQuestions.AsNoTracking()
            .Where(q => q.File.ImportJobId == id && q.Status == ImportQuestionStatuses.Draft)
            .GroupBy(q => q.ImportFileId)
            .Select(g => new { g.Key, Total = g.Count(), WithoutAnswer = g.Count(q => q.CorrectIndex == null) })
            .ToDictionaryAsync(g => g.Key, ct);

        var fileIds = job.Files.Select(f => f.Id).ToList();

        var pages = await _db.ImportPages.AsNoTracking()
            .Where(p => fileIds.Contains(p.ImportFileId))
            .Select(p => new { p.ImportFileId, p.PageNumber, p.Text })
            .ToListAsync(ct);

        var pagesByFile = pages.GroupBy(p => p.ImportFileId)
            .ToDictionary(g => g.Key, g => g.OrderBy(p => p.PageNumber).Select(p => (p.PageNumber, p.Text)).ToList());

        var kidsTrack = job.TrackId is int trackId
                        && await _db.Tracks.AsNoTracking().AnyAsync(t => t.Id == trackId && t.UniversityId == null, ct);

        var files = job.Files.OrderBy(f => f.Id).Select(f =>
        {
            var chapters = f.Chapters.OrderBy(c => c.SortOrder).ToList();
            var filePages = pagesByFile.GetValueOrDefault(f.Id) ?? [];

            var covered = chapters.SelectMany(c => Enumerable.Range(c.StartPage, c.EndPage - c.StartPage + 1)).ToHashSet();
            questionStats.TryGetValue(f.Id, out var stats);

            var isKidsTrack = kidsTrack && f.MatchedTrackId == job.TrackId;

            return new ImportFileResponse(
                f.Id, f.RelativePath, f.Status, f.Error, f.PageCount, f.ScannedPageCount,
                f.SubjectTitle, f.SourceType, f.ReferenceTitle, f.AcademicYear, f.InstructorName, f.InstructorRole,
                f.MatchedTrackId is null ? "Create" : "AddTo", f.MatchedTrackId,
                isKidsTrack ? "None" : f.MatchedReferenceId is null ? "Create" : "AddTo", f.MatchedReferenceId,
                f.ChapterSplitMethod,
                Math.Max(0, (f.PageCount ?? 0) - covered.Count),
                stats?.Total ?? 0,
                stats?.WithoutAnswer ?? 0,
                chapters.Select(c => new ImportChapterResponse(
                    c.Id, c.Title, c.StartPage, c.EndPage, c.SortOrder,
                    c.MatchedLevelId is null ? "Create" : "AddTo", c.MatchedLevelId, c.LevelId,
                    LessonSplitter.Split(c.Title, filePages.Where(p => p.PageNumber >= c.StartPage && p.PageNumber <= c.EndPage).ToList(),
                            job.LessonPages)
                        .Select(l => new ImportLessonPreview(l.Title, l.StartPage, l.EndPage))
                        .ToList()))
                    .ToList());
        }).ToList();

        // The questions that block activation, listed with their page so the review screen
        // can open the original beside each one and the admin can set the answer there.
        // The same rule as the approval's count: draft, and no correct answer.
        var unanswered = await _db.ImportQuestions.AsNoTracking()
            .Where(q => q.File.ImportJobId == id && q.Status == ImportQuestionStatuses.Draft && q.CorrectIndex == null)
            .OrderBy(q => q.ImportFileId).ThenBy(q => q.PageNumber).ThenBy(q => q.Id)
            .Take(200)
            .ToListAsync(ct);

        return new ImportJobResponse(
            job.Id, job.Status, job.SourceKind, job.OriginalName, job.UniversityId, job.FacultyId, job.StudyYearId,
            job.DepartmentId, job.TrackId, job.ChapterCount, job.LessonPages, job.ExtractImages, job.TotalBytes,
            job.FileCount, job.RightsAcknowledgedAt, job.Error, job.CreatedAt, job.CompletedAt, job.ApprovedAt, files)
        {
            GenerateQuestions = job.GenerateQuestions,
            DriveSourceId = job.DriveSourceId,
            UpdateMode = job.UpdateMode,
            Progress = job.Status == ImportJobStatuses.Fetching || job.FetchTotalFiles is not null
                ? new ImportFetchProgress(job.FetchedFiles, job.FetchTotalFiles, job.FetchedBytes, job.FetchTotalBytes)
                : null,
            QuizCreationError = job.QuizCreationError,
            QuizCreationFailedAt = job.QuizCreationFailedAt,
            UnansweredQuestions = unanswered.Select(ToQuestion).ToList()
        };
    }

    private static ImportQuestionResponse ToQuestion(ImportQuestion q) => new(
        q.Id, q.ImportFileId, q.PageNumber, q.Number, q.Kind, q.Text,
        JsonSerializer.Deserialize<List<string>>(q.OptionsJson, Json) ?? [],
        q.CorrectIndex, q.AnswerSource, q.Status, q.CreatedQuestionId)
    {
        Origin = q.Origin,
        TargetLessonId = q.TargetLessonId
    };

    private void DeleteFolder(string relativeFolder)
    {
        try
        {
            if (_storage.Resolve(relativeFolder) is { } path && Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch (IOException ex)
        {
            _logger.LogWarning(ex, "Could not delete import folder {Folder}.", relativeFolder);
        }
    }

    private static string? Clean(string? value, int max) =>
        string.IsNullOrWhiteSpace(value) ? null : Clip(value.Trim(), max);

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    private static Result<T> NotFound<T>() => Result<T>.Failure("الاستيراد غير موجود", ResultCodes.NotFound);
}
