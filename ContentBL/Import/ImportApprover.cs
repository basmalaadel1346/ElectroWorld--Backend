using System.Text.Json;
using ContentBL.DTOs;
using ContentBL.Services;
using ContentDA.Context;
using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Shared.Assessment;
using Shared.Common.Results;
using UglyToad.PdfPig;

namespace ContentBL.Import;

/// <summary>
/// Step 9 of the import: the reviewed preview becomes curriculum — every piece of it a
/// Draft. Nothing here is visible to a student until an admin publishes it.
///
/// * a subject is matched or created (Draft); files of one import naming the same new
///   subject create it once;
/// * a reference is matched or created (Draft) and linked — none on the kids track;
/// * each chapter joins its matched chapter or creates one; two files of one import
///   proposing the same new chapter ("Chapter 3" from the book and from the slides) make
///   ONE chapter, because that is what finishing either reference has to complete;
/// * each chapter is cut into Draft lessons that keep their file and page range, and
///   each page becomes a Text block that keeps its page — what split-screen review opens;
/// * the questions become an inactive quiz per lesson, through Assessment's contract.
///
/// Everything is validated before anything is written, and the content is written in
/// one transaction: an approval either happens entirely or not at all. Only the quizzes
/// come after the commit — they live in another module's tables — and a failure there
/// is reported as a warning with the lessons intact, never as a lost approval.
/// </summary>
public sealed class ImportApprover
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly ContentDbContext _db;
    private readonly MediaStorage _storage;
    private readonly ImportMatcher _matcher;
    private readonly IImportedQuestionWriter _questions;
    private readonly ILogger<ImportApprover> _logger;

    public ImportApprover(
        ContentDbContext db,
        MediaStorage storage,
        ImportMatcher matcher,
        IImportedQuestionWriter questions,
        ILogger<ImportApprover> logger)
    {
        _db = db;
        _storage = storage;
        _matcher = matcher;
        _questions = questions;
        _logger = logger;
    }

    public async Task<Result<ImportApprovalResponse>> ApproveAsync(int jobId, AdminScope scope, Guid userId, CancellationToken ct)
    {
        var job = await _db.ImportJobs
            .Include(j => j.Files).ThenInclude(f => f.Chapters)
            .FirstAsync(j => j.Id == jobId, ct);

        // The university may have been archived since the upload: closed to new content.
        if (job.UniversityId is int universityId
            && await _db.Universities.AnyAsync(u => u.Id == universityId && u.Status == UniversityStatuses.Archived, ct))
            return Result<ImportApprovalResponse>.Failure("الجامعة دي مؤرشفة ومقفولة لأي محتوى جديد — رجّعها Active الأول", ResultCodes.Conflict);

        var files = job.Files
            .Where(f => f.Status == ImportFileStatuses.Extracted && f.Chapters.Count > 0)
            .OrderBy(f => f.Id)
            .ToList();

        if (files.Count == 0)
            return Result<ImportApprovalResponse>.Failure("مفيش ولا ملف فيه شابترات للاستيراد");

        // ---- validate everything first: where each file goes, and that the admin may put it there
        var plans = new List<FilePlan>();
        var problems = new List<string>();

        foreach (var file in files)
        {
            var plan = await PlanAsync(job, file, scope, ct);

            if (plan.Problem is not null)
                problems.Add($"{file.RelativePath}: {plan.Problem}");
            else
                plans.Add(plan);
        }

        if (problems.Count > 0)
            return Result<ImportApprovalResponse>.Failure(string.Join(" | ", problems));

        var pages = await _db.ImportPages.AsNoTracking()
            .Where(p => files.Select(f => f.Id).Contains(p.ImportFileId))
            .Select(p => new { p.ImportFileId, p.PageNumber, p.Text, p.IsScanned, p.TextSource })
            .ToListAsync(ct);

        var pagesByFile = pages.GroupBy(p => p.ImportFileId)
            .ToDictionary(g => g.Key, g => g.ToDictionary(p => p.PageNumber, p => (p.Text, p.IsScanned, p.TextSource)));

        var questions = await _db.ImportQuestions
            .Where(q => q.File.ImportJobId == jobId && q.Status == ImportQuestionStatuses.Draft)
            .ToListAsync(ct);

        var report = new Report();
        var savedImages = new List<string>();
        var lessonPlacements = new List<LessonPlacement>();

        var textType = await EnsureContentTypeAsync("Text", ct);
        var imageType = job.ExtractImages ? await EnsureContentTypeAsync("Image", ct) : 0;

        await using var transaction = await _db.Database.BeginTransactionAsync(ct);

        try
        {
            // Claim the approval first. RowVersion makes a second, concurrent approval of the
            // same import fail here instead of creating everything twice.
            job.Status = ImportJobStatuses.Approved;
            job.ApprovedAt = DateTime.UtcNow;
            job.ApprovedByUserId = userId;
            job.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync(ct);

            var newSubjects = new Dictionary<string, Track>();
            var newReferences = new Dictionary<string, Reference>();
            var newChapters = new Dictionary<int, List<Level>>();

            foreach (var plan in plans)
            {
                var file = plan.File;
                var subject = await SubjectForAsync(plan, newSubjects, report, ct);
                var reference = plan.IsKidsTrack ? null : await ReferenceForAsync(plan, subject, newReferences, report, userId, ct);

                var filePages = pagesByFile.GetValueOrDefault(file.Id) ?? [];
                var created = newChapters.TryGetValue(subject.Id, out var list) ? list : newChapters[subject.Id] = [];

                // A Drive sync in Overwrite mode: a changed file updates the lessons its
                // previous version produced — same lesson ids, so progress and published
                // state stay — instead of adding new drafts beside them.
                var previous = job.UpdateMode == ContentDA.Entities.DriveUpdateModes.Overwrite ? file.PreviousImportFileId : null;
                var updatedOld = new HashSet<int>();

                PdfDocument? pdf = null;

                try
                {
                    if (job.ExtractImages && file.StoredPath is not null && _storage.Resolve(file.StoredPath) is { } path && File.Exists(path))
                        pdf = PdfDocument.Open(path, new ParsingOptions { UseLenientParsing = true });

                    foreach (var chapter in file.Chapters.OrderBy(c => c.SortOrder))
                    {
                        var level = await LevelForAsync(subject, chapter, created, report, ct);
                        chapter.LevelId = level.Id;

                        var chapterPages = Enumerable.Range(chapter.StartPage, chapter.EndPage - chapter.StartPage + 1)
                            .Where(filePages.ContainsKey)
                            .Select(n => (n, filePages[n].Text))
                            .ToList();

                        var nextSort = await _db.Lessons.Where(l => l.LevelId == level.Id)
                            .Select(l => (int?)l.SortOrder).MaxAsync(ct) ?? 0;

                        var oldLessons = previous is int prev
                            ? await _db.Lessons.Include(l => l.LessonContents)
                                .Where(l => l.LevelId == level.Id && l.SourceFileId == prev)
                                .OrderBy(l => l.SortOrder)
                                .ToListAsync(ct)
                            : [];

                        var proposals = LessonSplitter.Split(chapter.Title, chapterPages, job.LessonPages);

                        for (var index = 0; index < proposals.Count; index++)
                        {
                            var proposed = proposals[index];
                            Lesson lesson;
                            var block = 0;
                            List<LessonContent> kept = [];

                            if (index < oldLessons.Count)
                            {
                                // The n-th lesson of the chapter takes the n-th lesson's place.
                                lesson = oldLessons[index];
                                updatedOld.Add(lesson.Id);

                                lesson.Title = Clip(proposed.Title, 200);
                                lesson.SourceFileId = file.Id;
                                lesson.SourceStartPage = proposed.StartPage;
                                lesson.SourceEndPage = proposed.EndPage;

                                // The previous version's blocks go; blocks an admin added by hand
                                // (no source file) stay, after the new ones.
                                var imported = lesson.LessonContents.Where(c => c.SourceFileId == previous).ToList();
                                _db.LessonContents.RemoveRange(imported);

                                kept = lesson.LessonContents.Except(imported).OrderBy(c => c.SortOrder).ToList();
                                report.LessonsUpdated++;
                            }
                            else
                            {
                                lesson = new Lesson
                                {
                                    LevelId = level.Id,
                                    Title = Clip(proposed.Title, 200),
                                    SortOrder = ++nextSort,
                                    LessonType = "lesson",
                                    ReferenceId = reference?.Id,
                                    ChapterSource = reference?.SourceType,
                                    SourceFileId = file.Id,
                                    SourceStartPage = proposed.StartPage,
                                    SourceEndPage = proposed.EndPage,
                                    CreatedAt = DateTime.UtcNow
                                };

                                LessonPublishing.MakeDraft(lesson);
                                _db.Lessons.Add(lesson);
                                report.Lessons++;
                            }

                            for (var page = proposed.StartPage; page <= proposed.EndPage; page++)
                            {
                                if (!filePages.TryGetValue(page, out var content))
                                    continue;

                                // A scanned page OCR read HAS text now: it is worth a check, not a gap.
                                if (content.TextSource == ImportTextSources.Ocr)
                                    report.OcrPages++;
                                else if (content.IsScanned && content.Text.Length == 0)
                                    report.ScannedPages++;

                                if (content.Text.Length > 0)
                                    lesson.LessonContents.Add(new LessonContent
                                    {
                                        ContentTypeId = textType,
                                        Content = content.Text,
                                        SortOrder = ++block,
                                        SourceFileId = file.Id,
                                        SourcePage = page
                                    });

                                if (pdf is null)
                                    continue;

                                foreach (var png in PdfReader.Images(pdf, page))
                                {
                                    var url = SaveImage(png, savedImages);

                                    lesson.LessonContents.Add(new LessonContent
                                    {
                                        ContentTypeId = imageType,
                                        MediaUrl = url,
                                        SortOrder = ++block,
                                        SourceFileId = file.Id,
                                        SourcePage = page
                                    });

                                    report.Images++;
                                }
                            }

                            // Hand-added blocks of an updated lesson follow the new imported ones.
                            foreach (var content in kept)
                                content.SortOrder = ++block;

                            lessonPlacements.Add(new LessonPlacement(file.Id, lesson, proposed.StartPage, proposed.EndPage));
                        }
                    }
                }
                finally
                {
                    pdf?.Dispose();
                }

                // Lessons of the previous version the new one no longer has: a published one
                // is hidden (never deleted — learners' progress stays), a draft is left alone.
                if (previous is int previousFile)
                {
                    var leftovers = await _db.Lessons
                        .Where(l => l.SourceFileId == previousFile && !updatedOld.Contains(l.Id))
                        .ToListAsync(ct);

                    foreach (var leftover in leftovers.Where(l => l.Status == LessonStates.Published))
                    {
                        LessonPublishing.Withdraw(leftover);
                        report.LessonsHidden++;
                    }
                }

                await _db.SaveChangesAsync(ct);
            }

            await transaction.CommitAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            await transaction.RollbackAsync(CancellationToken.None);
            DeleteFiles(savedImages);
            _db.ChangeTracker.Clear();

            if (ex is DbUpdateConcurrencyException)
                return Result<ImportApprovalResponse>.Failure("الاستيراد ده اتوافق عليه أو اتغير من شاشة تانية", ResultCodes.Conflict);

            _logger.LogError(ex, "Approving import {ImportId} failed; nothing was created.", jobId);
            return Result<ImportApprovalResponse>.Failure("الموافقة فشلت ومفيش أي محتوى اتعمل — جرّب تاني");
        }
        catch (OperationCanceledException)
        {
            DeleteFiles(savedImages);
            throw;
        }

        await CreateQuizzesAsync(job, questions, lessonPlacements, report, ct);

        try
        {
            await RecordDriveImportAsync(job, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The content is approved; a missed bookkeeping row only means the next check
            // lists this file as changed again.
            _logger.LogWarning(ex, "Could not record the Drive revisions of import {ImportId}.", jobId);
        }

        if (report.ScannedPages > 0)
            report.Warnings.Add($"{report.ScannedPages} صفحة متصورة (scanned) من غير نص — محتاجة OCR أو كتابة يدوي");

        if (report.OcrPages > 0)
            report.Warnings.Add($"{report.OcrPages} صفحة اتقرت بالـ OCR — راجع نصها قبل النشر");

        _logger.LogInformation(
            "Import {ImportId} approved by {UserId}: {Lessons} draft lessons, {Questions} draft questions.",
            jobId, userId, report.Lessons, report.Questions);

        return Result<ImportApprovalResponse>.Success(new ImportApprovalResponse(
            jobId,
            report.SubjectsCreated.ToList(), report.SubjectsAddedTo.ToList(),
            report.ReferencesCreated.ToList(), report.ReferencesAddedTo.ToList(),
            report.ChaptersCreated, report.ChaptersAddedTo, report.Lessons, report.Images, report.Questions,
            report.Warnings,
            QuestionsWithoutAnswer: questions.Count(q => q.Status == ImportQuestionStatuses.Draft && q.CorrectIndex is null),
            QuizCreationFailed: job.QuizCreationFailedAt is not null)
        {
            LessonsUpdated = report.LessonsUpdated,
            LessonsHidden = report.LessonsHidden
        });
    }

    /// <summary>
    /// After a Drive import is approved: each Drive file now counts as imported at this
    /// revision, so the next "check for changes" compares against it.
    /// </summary>
    private async Task RecordDriveImportAsync(ImportJob job, CancellationToken ct)
    {
        if (job.DriveSourceId is not int sourceId)
            return;

        var now = DateTime.UtcNow;
        var imported = job.Files.Where(f => f.DriveFileId is not null && f.Status == ImportFileStatuses.Extracted).ToList();
        var ids = imported.Select(f => f.DriveFileId!).ToList();

        var rows = await _db.DriveSourceFiles
            .Where(r => r.DriveSourceId == sourceId && ids.Contains(r.DriveFileId))
            .ToListAsync(ct);

        foreach (var row in rows)
        {
            var file = imported.First(f => f.DriveFileId == row.DriveFileId);
            row.Revision = file.DriveRevision ?? row.Revision;
            row.ImportedAt = now;
            row.LastImportFileId = file.Id;
            row.LastImportJobId = job.Id;
        }

        var source = await _db.DriveSources.FirstOrDefaultAsync(s => s.Id == sourceId, ct);

        if (source is not null)
        {
            source.LastSyncedAt = now;
            source.PendingChanges = Math.Max(0, source.PendingChanges - rows.Count);
            source.UpdatedAt = now;
        }

        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Creates the quizzes an approval could not: every draft question placed in a lesson
    /// (<see cref="ImportQuestion.TargetLessonId"/>) that has no created question yet.
    /// Safe to call any number of times — the Assessment writer is idempotent on the
    /// import key, so a quiz that was created but whose ids were never recorded is found,
    /// not created twice.
    /// </summary>
    public async Task<ImportQuizRetryResult> RetryQuizzesAsync(int jobId, CancellationToken ct)
    {
        var job = await _db.ImportJobs.FirstAsync(j => j.Id == jobId, ct);

        var pending = await _db.ImportQuestions
            .Where(q => q.File.ImportJobId == jobId
                     && q.Status == ImportQuestionStatuses.Draft
                     && q.TargetLessonId != null
                     && q.CreatedQuestionId == null)
            .OrderBy(q => q.ImportFileId).ThenBy(q => q.PageNumber).ThenBy(q => q.Id)
            .ToListAsync(ct);

        var lessonIds = pending.Select(q => q.TargetLessonId!.Value).Distinct().ToList();
        var titles = await _db.Lessons.AsNoTracking()
            .Where(l => lessonIds.Contains(l.Id))
            .ToDictionaryAsync(l => l.Id, l => l.Title, ct);

        var created = 0;
        var failures = 0;

        foreach (var group in pending.GroupBy(q => q.TargetLessonId!.Value))
        {
            // A lesson deleted since approval takes its questions with it.
            if (!titles.TryGetValue(group.Key, out var title))
                continue;

            var questions = group.ToList();

            if (await WriteQuizAsync(jobId, group.Key, title, questions, ct))
                created += questions.Count(q => q.CreatedQuestionId is not null);
            else
                failures++;
        }

        job.QuizRetryCount++;
        job.QuizCreationError = failures == 0 ? null : $"{failures} درس لسه أسئلته ماتعملتش";
        job.QuizCreationFailedAt = failures == 0 ? null : DateTime.UtcNow;
        job.UpdatedAt = DateTime.UtcNow;

        await _db.SaveChangesAsync(ct);

        var remaining = await _db.ImportQuestions.CountAsync(q => q.File.ImportJobId == jobId
            && q.Status == ImportQuestionStatuses.Draft && q.TargetLessonId != null && q.CreatedQuestionId == null, ct);

        return new ImportQuizRetryResult(created, remaining, failures == 0);
    }

    // ---------------------------------------------------------------- planning

    private async Task<FilePlan> PlanAsync(ImportJob job, ImportFile file, AdminScope scope, CancellationToken ct)
    {
        var target = await _matcher.ResolveTargetAsync(job, ImportPathParser.Parse(file.RelativePath), ct);

        if (file.MatchedTrackId is int subjectId)
        {
            var subject = await _db.Tracks.AsNoTracking().FirstOrDefaultAsync(t => t.Id == subjectId, ct);

            if (subject is null || !scope.Covers(subject.UniversityId))
                return FilePlan.Fail(file, "المادة المختارة غير موجودة");

            var isKids = subject.UniversityId is null && subject.LearnerType == LearnerTypes.Child;

            if (!isKids && subject.UniversityId is null)
                return FilePlan.Fail(file, "المادة دي مش مادة جامعة ولا مسار الأطفال");

            return new FilePlan(file, target, subject.Id, isKids, null);
        }

        if (target.StudyYearId is not int yearId)
            return FilePlan.Fail(file, "مش عارف السنة الدراسية — اختارها في الرفع أو سمّي الفولدر بيها");

        var universityId = await _db.StudyYears.Where(y => y.Id == yearId).Select(y => (int?)y.Faculty.UniversityId).FirstOrDefaultAsync(ct);

        if (!scope.Covers(universityId))
            return FilePlan.Fail(file, "السنة الدراسية غير موجودة");

        if (string.IsNullOrWhiteSpace(file.SubjectTitle))
            return FilePlan.Fail(file, "اسم المادة ناقص — عدّله في المعاينة");

        return new FilePlan(file, target, null, false, null);
    }

    private async Task<Track> SubjectForAsync(FilePlan plan, Dictionary<string, Track> created, Report report, CancellationToken ct)
    {
        if (plan.SubjectId is int existing)
        {
            report.SubjectsAddedTo.Add(existing);
            return await _db.Tracks.FirstAsync(t => t.Id == existing, ct);
        }

        var yearId = plan.Target.StudyYearId!.Value;
        var key = $"{yearId}|{plan.Target.DepartmentId}|{ImportMatcher.Norm(plan.File.SubjectTitle)}";

        if (created.TryGetValue(key, out var subject))
            return subject;

        var year = await _db.StudyYears.Include(y => y.Faculty).FirstAsync(y => y.Id == yearId, ct);

        subject = new Track
        {
            Code = $"subj-{Guid.NewGuid():N}"[..17],
            LearnerType = LearnerTypes.UniversityStudent,
            Title = Clip(plan.File.SubjectTitle!.Trim(), 200),
            SortOrder = 0,
            IsActive = true,
            UsesChapters = true,
            AllowsSelfDeclaredSkip = true,
            UniversityId = year.Faculty.UniversityId,
            StudyYearId = yearId,
            DepartmentId = plan.Target.DepartmentId,
            Status = ContentStatuses.Draft,
            CreatedAt = DateTime.UtcNow
        };

        _db.Tracks.Add(subject);
        await _db.SaveChangesAsync(ct);

        created[key] = subject;
        report.SubjectsCreated.Add(subject.Id);
        plan.File.MatchedTrackId = subject.Id;

        return subject;
    }

    private async Task<Reference> ReferenceForAsync(
        FilePlan plan, Track subject, Dictionary<string, Reference> created, Report report, Guid userId, CancellationToken ct)
    {
        var file = plan.File;

        var sourceType = file.SourceType ?? ReferenceSourceTypes.Book;
        var title = Clip(string.IsNullOrWhiteSpace(file.ReferenceTitle)
            ? Path.GetFileNameWithoutExtension(file.RelativePath)
            : file.ReferenceTitle.Trim(), 300);

        if (file.SourceType is null)
            report.Warnings.Add($"{file.RelativePath}: نوع المرجع مش معروف فاتسجل كتاب (book) — غيّره لو مش كده");

        // A file whose match was computed against a subject created a moment ago has none;
        // look again now that the subject exists.
        var matched = file.MatchedReferenceId
            ?? await _matcher.MatchReferenceAsync(subject.Id, file, ct);

        if (matched is int referenceId && await _db.SubjectReferences.AnyAsync(s => s.TrackId == subject.Id && s.ReferenceId == referenceId, ct))
        {
            report.ReferencesAddedTo.Add(referenceId);
            return await _db.References.FirstAsync(r => r.Id == referenceId, ct);
        }

        var key = $"{subject.Id}|{sourceType}|{ImportMatcher.Norm(title)}|{file.AcademicYear}|{ImportMatcher.Norm(file.InstructorName)}";

        if (created.TryGetValue(key, out var reference))
            return reference;

        var now = DateTime.UtcNow;

        reference = new Reference
        {
            SourceType = sourceType,
            Title = title,
            AcademicYear = file.AcademicYear,
            InstructorName = file.InstructorName,
            InstructorRole = file.InstructorRole,
            Status = ContentStatuses.Draft,
            OwnerUniversityId = subject.UniversityId,
            CreatedByUserId = userId,
            CreatedAt = now,
            UpdatedAt = now
        };

        reference.Subjects.Add(new SubjectReference { TrackId = subject.Id, LinkedAt = now });

        _db.References.Add(reference);
        await _db.SaveChangesAsync(ct);

        created[key] = reference;
        report.ReferencesCreated.Add(reference.Id);
        file.MatchedReferenceId = reference.Id;

        return reference;
    }

    private async Task<Level> LevelForAsync(Track subject, ImportChapter chapter, List<Level> createdHere, Report report, CancellationToken ct)
    {
        if (chapter.MatchedLevelId is int levelId)
        {
            var matched = await _db.Levels.FirstOrDefaultAsync(l => l.Id == levelId && l.TrackId == subject.Id && !l.IsArchived, ct);

            if (matched is not null)
            {
                report.ChaptersAddedTo++;
                return matched;
            }

            report.Warnings.Add($"الشابتر \"{chapter.Title}\": الشابتر اللي كان متطابق معاه اتأرشف أو اتمسح، فاتعمل شابتر جديد");
        }

        // A chapter another file of this import created a moment ago: the book's chapter 3
        // and the slides' chapter 3 are one chapter.
        var title = ImportMatcher.Norm(chapter.Title);
        var number = ImportMatcher.NumberOf(chapter.Title);

        var sibling = createdHere.FirstOrDefault(l => ImportMatcher.Norm(l.Title) == title)
                   ?? (number is null ? null : createdHere.FirstOrDefault(l => ImportMatcher.NumberOf(l.Title) == number));

        if (sibling is not null)
        {
            report.ChaptersAddedTo++;
            return sibling;
        }

        var order = await _db.Levels.Where(l => l.TrackId == subject.Id).Select(l => (int?)l.Order).MaxAsync(ct) ?? 0;

        var level = new Level { Title = Clip(chapter.Title, 200), Order = order + 1, TrackId = subject.Id };

        _db.Levels.Add(level);
        await _db.SaveChangesAsync(ct);

        createdHere.Add(level);
        report.ChaptersCreated++;

        return level;
    }

    // ---------------------------------------------------------------- after the commit

    /// <summary>Each question goes to the lesson whose pages it was printed on.</summary>
    private async Task CreateQuizzesAsync(
        ImportJob job, List<ImportQuestion> questions, List<LessonPlacement> lessons, Report report, CancellationToken ct)
    {
        var jobId = job.Id;
        var orphaned = 0;
        var byLesson = new Dictionary<LessonPlacement, List<ImportQuestion>>();

        foreach (var question in questions.OrderBy(q => q.ImportFileId).ThenBy(q => q.PageNumber).ThenBy(q => q.Id))
        {
            var home = lessons.FirstOrDefault(l =>
                l.FileId == question.ImportFileId && l.StartPage <= question.PageNumber && question.PageNumber <= l.EndPage);

            if (home is null)
            {
                orphaned++;
                continue;
            }

            (byLesson.TryGetValue(home, out var list) ? list : byLesson[home] = []).Add(question);
        }

        if (orphaned > 0)
            report.Warnings.Add($"{orphaned} سؤال في صفحات مش داخلة في أي شابتر فماتعملوش");

        // Recorded BEFORE the quizzes are written: if the next step fails, these rows are
        // what a retry works from — the content is already committed and must not be redone.
        foreach (var (placement, group) in byLesson)
            foreach (var question in group)
                question.TargetLessonId = placement.Lesson.Id;

        await _db.SaveChangesAsync(ct);

        var failed = 0;

        foreach (var (placement, group) in byLesson)
        {
            if (await WriteQuizAsync(jobId, placement.Lesson.Id, placement.Lesson.Title, group, ct))
            {
                report.Questions += group.Count(q => q.CreatedQuestionId is not null);
            }
            else
            {
                failed++;
                report.Warnings.Add(
                    $"أسئلة درس \"{placement.Lesson.Title}\" ماتعملتش — هتتعاد تلقائياً، أو اضغط \"إعادة إنشاء الأسئلة\"");
            }
        }

        if (failed > 0)
        {
            // Persisted, not only reported: the import page shows it and the worker retries.
            job.QuizCreationError = $"{failed} درس أسئلته ماتعملتش";
            job.QuizCreationFailedAt = DateTime.UtcNow;
        }

        var unanswered = questions.Count(q => q.Status == ImportQuestionStatuses.Draft && q.CorrectIndex is null);
        if (unanswered > 0)
            report.Warnings.Add($"{unanswered} سؤال من غير إجابة صحيحة — مش هيتفعّل لحد ما تحددها");

        await _db.SaveChangesAsync(ct);
    }

    /// <summary>One lesson's draft quiz, idempotent on the import key. False when the Assessment side failed.</summary>
    private async Task<bool> WriteQuizAsync(int jobId, int lessonId, string lessonTitle, List<ImportQuestion> group, CancellationToken ct)
    {
        try
        {
            var result = await _questions.CreateDraftLessonQuizAsync(
                lessonId,
                $"أسئلة: {lessonTitle}",
                group.Select(q => new ImportedQuestion(
                    q.Text, q.Kind,
                    JsonSerializer.Deserialize<List<string>>(q.OptionsJson, Json) ?? [],
                    q.CorrectIndex, q.PageNumber)).ToList(),
                // One quiz per import and lesson, however often this step is retried.
                importKey: $"import:{jobId}:lesson:{lessonId}",
                cancellationToken: ct);

            for (var i = 0; i < group.Count && i < result.QuestionIds.Count; i++)
                group[i].CreatedQuestionId = result.QuestionIds[i];

            await _db.SaveChangesAsync(ct);
            return true;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Creating the draft quiz of lesson {LessonId} (import {ImportId}) failed.", lessonId, jobId);
            return false;
        }
    }

    // ---------------------------------------------------------------- helpers

    private async Task<int> EnsureContentTypeAsync(string name, CancellationToken ct)
    {
        var id = await _db.ContentTypes.Where(t => t.Name == name).Select(t => (int?)t.Id).FirstOrDefaultAsync(ct);

        if (id is int existing)
            return existing;

        var type = new ContentType { Name = name };
        _db.ContentTypes.Add(type);
        await _db.SaveChangesAsync(ct);
        return type.Id;
    }

    private string SaveImage(byte[] png, List<string> saved)
    {
        var folder = _storage.EnsureFolder(MediaStorage.LessonImagesFolder);
        var name = $"{Guid.NewGuid()}.png";
        var path = Path.Combine(folder, name);

        File.WriteAllBytes(path, png);
        saved.Add(path);

        return $"/{MediaStorage.LessonImagesFolder}/{name}";
    }

    private void DeleteFiles(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            try
            {
                File.Delete(path);
            }
            catch (IOException ex)
            {
                _logger.LogWarning(ex, "Could not delete {Path} after a failed approval.", path);
            }
        }
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];

    private sealed record FilePlan(ImportFile File, ResolvedTarget Target, int? SubjectId, bool IsKidsTrack, string? Problem)
    {
        public static FilePlan Fail(ImportFile file, string problem) => new(file, new ResolvedTarget(null, null, null, null), null, false, problem);
    }

    private sealed record LessonPlacement(int FileId, Lesson Lesson, int StartPage, int EndPage);

    private sealed class Report
    {
        public HashSet<int> SubjectsCreated { get; } = [];
        public HashSet<int> SubjectsAddedTo { get; } = [];
        public HashSet<int> ReferencesCreated { get; } = [];
        public HashSet<int> ReferencesAddedTo { get; } = [];
        public int ChaptersCreated { get; set; }
        public int ChaptersAddedTo { get; set; }
        public int Lessons { get; set; }
        public int Images { get; set; }
        public int Questions { get; set; }
        public int ScannedPages { get; set; }
        public int OcrPages { get; set; }
        public int LessonsUpdated { get; set; }
        public int LessonsHidden { get; set; }
        public List<string> Warnings { get; } = [];
    }
}

/// <param name="QuestionsCreated">Questions created by this retry.</param>
/// <param name="QuestionsStillPending">Placed questions that still have no quiz.</param>
/// <param name="Completed">
/// True when no lesson's quiz failed this time. Questions whose lesson was deleted since
/// approval stay in <paramref name="QuestionsStillPending"/> — no retry can create them.
/// </param>
public sealed record ImportQuizRetryResult(int QuestionsCreated, int QuestionsStillPending, bool Completed);
