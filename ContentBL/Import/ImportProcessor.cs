using System.Text.Json;
using ContentBL.Services;
using ContentDA.Context;
using ContentDA.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Shared.Common.Realtime;
using Shared.Content;
using Shared.Tutoring.Contracts;
using UglyToad.PdfPig;

namespace ContentBL.Import;

/// <summary>
/// Steps 3–7 of an import, in the background: read each PDF (text page by page, scanned
/// pages flagged), split it into chapters (admin's count → bookmarks → headings → size),
/// find the printed questions and their answer key, and match subject, reference and
/// chapters against what already exists. The import is then ReadyForReview — or Failed,
/// with a reason the admin can read.
///
/// One import at a time per tick, claimed with a conditional update so two API instances
/// never process the same one. An import left in Processing by a crashed instance is
/// requeued after <c>Import:StuckProcessingMinutes</c> (30 by default).
///
/// The reading itself is deterministic. Two optional AI steps sit on top of it, through
/// <see cref="IImportAiServices"/> (the free Gemini model first, verify-and-fix on every
/// reply): OCR of scanned pages (<c>Import:OcrEnabled</c>, capped per import), and
/// questions generated from each chapter when the admin asked for them. Either one
/// failing leaves the import exactly as it would have been without it.
/// </summary>
public sealed class ImportProcessor
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly ContentDbContext _db;
    private readonly MediaStorage _storage;
    private readonly ImportMatcher _matcher;
    private readonly ImportApprover _approver;
    private readonly ImportSettings _settings;
    private readonly ILearnerNotifier _notifier;
    private readonly IImportAiServices _ai;
    private readonly ILogger<ImportProcessor> _logger;

    // Per import: OCR pages and generated questions still allowed (Import:MaxOcrPagesPerImport …).
    private int _ocrBudget;
    private int _generationBudget;

    public ImportProcessor(
        ContentDbContext db,
        MediaStorage storage,
        ImportMatcher matcher,
        ImportApprover approver,
        IOptions<ImportSettings> settings,
        ILearnerNotifier notifier,
        ILogger<ImportProcessor> logger,
        IImportAiServices? ai = null)
    {
        _ai = ai ?? NullImportAiServices.Instance;
        _db = db;
        _storage = storage;
        _matcher = matcher;
        _approver = approver;
        _settings = settings.Value;
        _notifier = notifier;
        _logger = logger;
    }

    /// <summary>Processes the oldest queued import, if any. True when one was processed.</summary>
    public async Task<bool> ProcessNextAsync(CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var staleBefore = now - _settings.StuckProcessingAfter;

        // Requeue imports a crashed instance left half done. Their partial rows are
        // removed when they are picked up again.
        await _db.ImportJobs
            .Where(j => j.Status == ImportJobStatuses.Processing && j.ProcessingStartedAt < staleBefore)
            .ExecuteUpdateAsync(s => s.SetProperty(j => j.Status, ImportJobStatuses.Queued), ct);

        var candidate = await _db.ImportJobs.AsNoTracking()
            .Where(j => j.Status == ImportJobStatuses.Queued)
            .OrderBy(j => j.CreatedAt)
            .Select(j => (int?)j.Id)
            .FirstOrDefaultAsync(ct);

        if (candidate is not int id)
            return false;

        var claimed = await _db.ImportJobs
            .Where(j => j.Id == id && j.Status == ImportJobStatuses.Queued)
            .ExecuteUpdateAsync(s => s
                .SetProperty(j => j.Status, ImportJobStatuses.Processing)
                .SetProperty(j => j.ProcessingStartedAt, now)
                .SetProperty(j => j.UpdatedAt, now), ct);

        if (claimed == 0)
            return true; // Another instance took it; there may be more.

        await ProcessAsync(id, ct);
        return true;
    }

    /// <summary>
    /// Retries the quiz step of approved imports whose quiz creation failed, a few minutes
    /// after the failure and at most <c>Import:MaxAutomaticQuizRetries</c> times — the
    /// admin can always retry by hand. Returns how many imports were retried.
    /// </summary>
    public async Task<int> RetryFailedQuizzesAsync(CancellationToken ct)
    {
        var max = _settings.EffectiveMaxAutomaticQuizRetries;

        if (max == 0)
            return 0;

        var due = DateTime.UtcNow.AddMinutes(-5);

        var ids = await _db.ImportJobs.AsNoTracking()
            .Where(j => j.Status == ImportJobStatuses.Approved
                     && j.QuizCreationFailedAt != null
                     && j.QuizCreationFailedAt < due
                     && j.QuizRetryCount < max)
            .OrderBy(j => j.QuizCreationFailedAt)
            .Select(j => j.Id)
            .Take(5)
            .ToListAsync(ct);

        foreach (var id in ids)
        {
            _db.ChangeTracker.Clear();
            var result = await _approver.RetryQuizzesAsync(id, ct);

            _logger.LogInformation(
                "Retried the quizzes of import {ImportId}: {Created} created, {Pending} still pending.",
                id, result.QuestionsCreated, result.QuestionsStillPending);
        }

        return ids.Count;
    }

    /// <summary>Processes one claimed import. Public for tests.</summary>
    public async Task ProcessAsync(int id, CancellationToken ct)
    {
        _db.ChangeTracker.Clear();

        var job = await _db.ImportJobs.Include(j => j.Files).FirstAsync(j => j.Id == id, ct);

        // Cancelled between the claim and now.
        if (job.Status != ImportJobStatuses.Processing)
            return;

        try
        {
            await ResetAsync(job, ct);

            _ocrBudget = _settings.OcrEnabled ? _settings.EffectiveMaxOcrPagesPerImport : 0;
            _generationBudget = job.GenerateQuestions ? _settings.EffectiveMaxGeneratedQuestionsPerImport : 0;

            // Only files that have their bytes: a Drive file that could not be fetched keeps
            // its own reason (Failed) instead of becoming "the original is missing".
            foreach (var file in job.Files.Where(Readable).OrderBy(f => f.Id))
                await ProcessFileAsync(job, file, ct);

            var extracted = job.Files.Count(f => f.Status == ImportFileStatuses.Extracted);

            job.Status = extracted > 0 ? ImportJobStatuses.ReadyForReview : ImportJobStatuses.Failed;
            job.Error = extracted > 0 ? null : "مفيش ولا ملف اتقرا — شوف سبب كل ملف";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Import {ImportId} failed.", id);

            _db.ChangeTracker.Clear();
            job = await _db.ImportJobs.FirstAsync(j => j.Id == id, CancellationToken.None);

            if (job.Status != ImportJobStatuses.Processing)
                return;

            job.Status = ImportJobStatuses.Failed;
            job.Error = "حصل خطأ غير متوقع أثناء القراءة";
        }

        job.CompletedAt = DateTime.UtcNow;
        job.UpdatedAt = DateTime.UtcNow;

        try
        {
            await _db.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateConcurrencyException)
        {
            // The admin cancelled it while it was being read (RowVersion changed): the
            // cancellation stands and this result is discarded.
            _logger.LogInformation("Import {ImportId} was cancelled while it was being read; its result is discarded.", id);
            return;
        }

        _logger.LogInformation("Import {ImportId} processed: {Status}.", id, job.Status);

        await _notifier.ImportStatusChangedAsync(job.CreatedByUserId, job.Id, job.Status, job.Error, CancellationToken.None);

        // Automatic Drive sync: approved with nobody at the screen, under the folder's
        // standing rights declaration, with the rights of the admin who connected it.
        if (job.AutoApprove && job.Status == ImportJobStatuses.ReadyForReview)
            await AutoApproveAsync(job, CancellationToken.None);
    }

    private async Task AutoApproveAsync(ImportJob job, CancellationToken ct)
    {
        _db.ChangeTracker.Clear();

        var scope = job.UniversityId is int universityId
            ? new AdminScope(false, new HashSet<int> { universityId })
            : new AdminScope(true, new HashSet<int>());

        var result = await _approver.ApproveAsync(job.Id, scope, job.CreatedByUserId, ct);

        if (result.IsSuccess)
            _logger.LogInformation("Import {ImportId} was approved automatically (Drive sync).", job.Id);
        else
            _logger.LogWarning("Automatic approval of import {ImportId} failed: {Error}. It waits for an admin.", job.Id, result.Error);

        await _notifier.ImportStatusChangedAsync(job.CreatedByUserId, job.Id,
            result.IsSuccess ? ImportJobStatuses.Approved : ImportJobStatuses.ReadyForReview,
            result.IsSuccess ? null : result.Error, ct);
    }

    /// <summary>A file this run can read: not skipped, and (for a Drive import) actually fetched.</summary>
    private static bool Readable(ImportFile file) =>
        file.Status != ImportFileStatuses.Skipped
        && !(file.DriveFileId is not null && file.StoredPath is null);

    private async Task ProcessFileAsync(ImportJob job, ImportFile file, CancellationToken ct)
    {
        var path = file.StoredPath is null ? null : _storage.Resolve(file.StoredPath);

        if (path is null || !File.Exists(path))
        {
            Fail(file, "الملف الأصلي مش موجود");
            return;
        }

        PdfReadResult read;

        try
        {
            read = PdfReader.Read(path, _settings.EffectiveMaxPagesPerFile, _settings.ScannedPageCharThreshold);
        }
        catch (InvalidDataException ex)
        {
            Fail(file, ex.Message);
            return;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // A damaged or encrypted PDF is that file's problem, not the import's.
            _logger.LogWarning(ex, "Could not read import file {FileId}.", file.Id);
            Fail(file, "الملف ده مش PDF سليم أو محمي بباسورد");
            return;
        }

        file.PageCount = read.PageCount;

        var pages = read.Pages.Select(p => new WorkingPage(p.Number, p.Text, p.IsScanned)).ToList();

        // Scanned pages first: chapters, lessons and questions are found in their text too.
        await ReadScannedPagesAsync(path, pages, ct);

        file.ScannedPageCount = pages.Count(p => p.IsScanned);

        foreach (var page in pages)
            _db.ImportPages.Add(new ImportPage
            {
                ImportFileId = file.Id,
                PageNumber = page.Number,
                Text = page.Text,
                CharCount = page.Text.Length,
                IsScanned = page.IsScanned,
                TextSource = page.Source,
                OcrProvider = page.OcrProvider
            });

        var split = ChapterSplitter.Split(
            pages.Select(p => p.Text).ToList(),
            read.Bookmarks,
            job.ChapterCount,
            _settings.EffectiveDefaultChapterPages,
            Path.GetFileNameWithoutExtension(file.RelativePath));

        file.ChapterSplitMethod = split.Method;

        var chapters = split.Chapters.Select((c, i) => new ImportChapter
        {
            ImportFileId = file.Id,
            Title = Clip(string.IsNullOrWhiteSpace(c.Title)
                ? Path.GetFileNameWithoutExtension(file.RelativePath)
                : c.Title.Trim(), 200),
            StartPage = c.StartPage,
            EndPage = c.EndPage,
            SortOrder = i + 1
        }).ToList();

        _db.ImportChapters.AddRange(chapters);

        foreach (var question in QuestionExtractor.Extract(pages.Select(p => (p.Number, p.Text)).ToList()))
            _db.ImportQuestions.Add(new ImportQuestion
            {
                ImportFileId = file.Id,
                PageNumber = question.Page,
                Number = Clip(question.Number, 20),
                Kind = question.Kind,
                Text = Clip(question.Text, 2000),
                OptionsJson = JsonSerializer.Serialize(question.Options.Select(o => Clip(o, 500)).ToList(), Json),
                CorrectIndex = question.CorrectIndex,
                AnswerSource = question.CorrectIndex is null ? ImportAnswerSources.None : ImportAnswerSources.Key,
                Status = ImportQuestionStatuses.Draft,
                Origin = ImportQuestionOrigins.Printed
            });

        if (job.GenerateQuestions)
            await GenerateQuestionsAsync(job, file, chapters, pages, ct);

        var target = await _matcher.ResolveTargetAsync(job, ImportPathParser.Parse(file.RelativePath), ct);
        file.MatchedTrackId = await _matcher.MatchSubjectAsync(job, target, file.SubjectTitle, ct);
        file.MatchedReferenceId = file.MatchedTrackId is int subjectId ? await _matcher.MatchReferenceAsync(subjectId, file, ct) : null;

        if (file.MatchedTrackId is int matched)
            await _matcher.MatchChaptersAsync(matched, chapters, ct);

        file.Status = ImportFileStatuses.Extracted;

        var ocr = pages.Count(p => p.Source == ImportTextSources.Ocr);
        var unread = pages.Count(p => p.Source == ImportTextSources.None);

        file.Error = (ocr, unread) switch
        {
            (0, 0) => null,
            (_, 0) => $"{ocr} صفحة متصورة اتقرت بالـ OCR — راجعها جنب الأصل",
            (0, _) => $"{unread} صفحة متصورة من غير نص — محتاجة كتابة يدوي",
            _ => $"{ocr} صفحة اتقرت بالـ OCR (راجعها) و{unread} صفحة متصورة ماتقريتش"
        };

        // One file at a time: a book's pages are the bulk of an import.
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// OCR of the scanned pages, through the AI integration's provider chain, while the
    /// import's OCR budget lasts. A page no provider could read stays scanned and empty
    /// (TextSource None) — exactly what it was before OCR existed.
    /// </summary>
    private async Task ReadScannedPagesAsync(string path, List<WorkingPage> pages, CancellationToken ct)
    {
        var scanned = pages.Where(p => p.IsScanned).ToList();

        foreach (var page in scanned)
            page.Source = ImportTextSources.None;

        if (scanned.Count == 0 || _ocrBudget <= 0 || !_ai.CanReadScannedPages)
            return;

        using var document = PdfDocument.Open(path, new ParsingOptions { UseLenientParsing = true });

        foreach (var page in scanned)
        {
            if (_ocrBudget <= 0)
                break;

            if (PdfReader.ScanImage(document, page.Number) is not { } image)
                continue;

            _ocrBudget--;

            ImportOcrResult? result;

            try
            {
                result = await _ai.ReadPageAsync(image.Bytes, image.MediaType, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "OCR of page {Page} failed; it stays unread.", page.Number);
                continue;
            }

            if (result is null || string.IsNullOrWhiteSpace(result.Text))
                continue;

            page.Text = PdfReader.Normalize(result.Text);
            page.Source = ImportTextSources.Ocr;
            page.OcrProvider = result.Provider.Length <= 20 ? result.Provider : result.Provider[..20];
        }
    }

    /// <summary>
    /// AI-generated questions for each chapter, when the admin asked for them: grounded in
    /// the chapter's text (the generator must quote the sentence that answers each one),
    /// stored as drafts with Origin Generated and AnswerSource Ai, placed on the page their
    /// quote came from. Reviewed and activated like every other question.
    /// </summary>
    private async Task GenerateQuestionsAsync(
        ImportJob job, ImportFile file, List<ImportChapter> chapters, List<WorkingPage> pages, CancellationToken ct)
    {
        if (_generationBudget <= 0 || !_ai.CanGenerateQuestions)
            return;

        var audience = job.UniversityId is null ? AiAudiences.Child : AiAudiences.UniversityStudent;

        foreach (var chapter in chapters.OrderBy(c => c.SortOrder))
        {
            if (_generationBudget <= 0)
                break;

            var chapterPages = pages.Where(p => p.Number >= chapter.StartPage && p.Number <= chapter.EndPage && p.Text.Length > 0).ToList();
            var text = string.Join("\n\n", chapterPages.Select(p => p.Text));

            // Too little text to ground a question in: a cover page, a figure-only chapter.
            if (text.Length < 400)
                continue;

            if (text.Length > 16_000)
                text = text[..16_000];

            var count = Math.Min(_settings.EffectiveGeneratedQuestionsPerChapter, _generationBudget);

            IReadOnlyList<ImportGeneratedQuestion> generated;

            try
            {
                generated = await _ai.GenerateQuestionsAsync(
                    new ImportQuestionGenerationRequest(chapter.Title, text, BidiText.HasArabic(text) ? "ar" : "en", count, audience), ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Generating questions for a chapter of import file {FileId} failed; it gets none.", file.Id);
                continue;
            }

            foreach (var question in generated.Take(count))
            {
                _db.ImportQuestions.Add(new ImportQuestion
                {
                    ImportFileId = file.Id,
                    PageNumber = PageOf(question.SourceQuote, chapterPages) ?? chapter.StartPage,
                    Kind = question.Kind,
                    Text = Clip(question.Text, 2000),
                    OptionsJson = JsonSerializer.Serialize(question.Options.Select(o => Clip(o, 500)).ToList(), Json),
                    CorrectIndex = question.CorrectIndex,
                    AnswerSource = ImportAnswerSources.Ai,
                    Status = ImportQuestionStatuses.Draft,
                    Origin = ImportQuestionOrigins.Generated
                });

                _generationBudget--;
            }
        }
    }

    /// <summary>The page whose text holds the quote (whitespace and case ignored), if any.</summary>
    private static int? PageOf(string quote, List<WorkingPage> pages)
    {
        var needle = Squash(quote);

        if (needle.Length < 8)
            return null;

        return pages.FirstOrDefault(p => Squash(p.Text).Contains(needle, StringComparison.OrdinalIgnoreCase))?.Number;
    }

    internal static string Squash(string? text) =>
        string.Concat((text ?? string.Empty).Where(c => !char.IsWhiteSpace(c)));

    /// <summary>A page while it is being read: its text may still be replaced by OCR.</summary>
    private sealed class WorkingPage
    {
        public WorkingPage(int number, string text, bool isScanned)
        {
            Number = number;
            Text = text;
            IsScanned = isScanned;
        }

        public int Number { get; }

        public string Text { get; set; }

        public bool IsScanned { get; }

        public string Source { get; set; } = ImportTextSources.Text;

        public string? OcrProvider { get; set; }
    }

    /// <summary>Removes what an earlier, interrupted run of this import wrote.</summary>
    private async Task ResetAsync(ImportJob job, CancellationToken ct)
    {
        var fileIds = job.Files.Select(f => f.Id).ToList();

        await _db.ImportQuestions.Where(q => fileIds.Contains(q.ImportFileId)).ExecuteDeleteAsync(ct);
        await _db.ImportChapters.Where(c => fileIds.Contains(c.ImportFileId)).ExecuteDeleteAsync(ct);
        await _db.ImportPages.Where(p => fileIds.Contains(p.ImportFileId)).ExecuteDeleteAsync(ct);

        foreach (var file in job.Files.Where(Readable))
        {
            file.Status = ImportFileStatuses.Pending;
            file.Error = null;
        }
    }

    private static void Fail(ImportFile file, string reason)
    {
        file.Status = ImportFileStatuses.Failed;
        file.Error = reason;
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];
}
