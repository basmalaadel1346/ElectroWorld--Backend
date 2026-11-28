using ContentBL.DTOs;
using ContentBL.Import;
using ContentBL.Services;
using ElectroWorld.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.Api;
using Shared.Common.Results;
using Shared.Users;

namespace ElectroWorld.Controllers.Content;

/// <summary>
/// Content import: upload a PDF, a ZIP or a whole folder → the server checks
/// and reads it in the background → the admin reviews and edits an editable preview, side
/// by side with the original pages → approve, and everything becomes **Draft** content.
///
/// | | Platform admin | University admin |
/// |---|---|---|
/// | Import into a university | every university | own university only |
/// | Import into the kids track | yes | — (404) |
///
/// The flow, for the dashboard:
/// 1. `POST /api/admin/imports` (multipart) → `status: Queued`.
/// 2. Wait for the SignalR event `importStatusChanged` on `/hubs/learner` (or poll
///    `GET /api/admin/imports/{id}`) → `ReadyForReview` or `Failed`.
/// 3. Review: `GET /api/admin/imports/{id}` (files, matches, chapters, proposed lessons),
///    `…/questions`, `…/files/{fileId}/pages/{n}` (page text + word boxes for the split
///    screen), `…/files/{fileId}/original` (the PDF itself). Fix with the PUT/POST/PATCH
///    endpoints below — only while `ReadyForReview`.
/// 4. `POST /api/admin/imports/{id}/approve` → Draft subjects, references, chapters,
///    lessons and inactive quizzes. Publishing is the existing lesson/subject endpoints.
/// </summary>
[ApiController]
[Route("api/admin/imports")]
[Authorize(Roles = AppRoles.AnyAdmin)]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
[ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status403Forbidden)]
public class ImportsAdminController : ControllerBase
{
    // The hard ceiling the framework enforces; Import:MaxUploadMegabytes (≤ 2 GB) is checked below it.
    private const long FrameworkUploadCeiling = 2L * 1024 * 1024 * 1024;

    private readonly ImportService _service;
    private readonly ImportUploadService _uploads;
    private readonly ImportSettings _settings;

    public ImportsAdminController(ImportService service, ImportUploadService uploads, IOptions<ImportSettings> settings)
    {
        _service = service;
        _uploads = uploads;
        _settings = settings.Value;
    }

    // ------------------------------------------------------------------ resumable uploads

    /// <summary>Open a resumable upload of one large PDF or ZIP (a folder: ZIP it first).</summary>
    /// <remarks>
    /// For files too large for one request. Then send the file in chunks with
    /// `PUT …/uploads/{id}?offset=N` (body: the raw bytes, `application/octet-stream`, at most
    /// `chunkBytes`), and finish with `POST …/uploads/{id}/complete` and the usual import
    /// fields. A dropped connection costs one chunk: `GET …/uploads/{id}` says where to resume
    /// (`receivedBytes`). Unfinished uploads are deleted after `Import:UploadSessionHours`.
    /// </remarks>
    [HttpPost("uploads")]
    [ProducesResponseType(typeof(ApiResponse<ImportUploadResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ImportUploadResponse>), StatusCodes.Status400BadRequest)]
    public async Task<IActionResult> OpenUpload([FromBody] OpenImportUploadRequest request, CancellationToken ct) =>
        this.From(await _uploads.OpenAsync(request, Actor, ct), "تم فتح الرفع");

    /// <summary>Where a resumable upload stands: how many bytes arrived, so the client knows where to resume.</summary>
    [HttpGet("uploads/{uploadId:guid}")]
    [ProducesResponseType(typeof(ApiResponse<ImportUploadResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ImportUploadResponse>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> GetUpload(Guid uploadId, CancellationToken ct) =>
        this.From(await _uploads.GetAsync(uploadId, Actor, ct));

    /// <summary>One chunk of a resumable upload, written at `offset` (which must equal `receivedBytes`).</summary>
    [HttpPut("uploads/{uploadId:guid}")]
    [Consumes("application/octet-stream")]
    [RequestSizeLimit(65L * 1024 * 1024)]
    [ProducesResponseType(typeof(ApiResponse<ImportUploadResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ImportUploadResponse>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> WriteChunk(Guid uploadId, [FromQuery] long offset, CancellationToken ct) =>
        this.From(await _uploads.WriteChunkAsync(uploadId, offset, Request.Body, Request.ContentLength, Actor, ct));

    /// <summary>Finish a resumable upload: it becomes an import, through every check a normal upload gets.</summary>
    [HttpPost("uploads/{uploadId:guid}/complete")]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> CompleteUpload(Guid uploadId, [FromBody] CreateImportRequest request, CancellationToken ct) =>
        this.From(await _uploads.CompleteAsync(uploadId, request, Actor, ct), "تم الرفع وجاري قراءة الملفات");

    /// <summary>Abandon a resumable upload; its bytes are deleted.</summary>
    [HttpDelete("uploads/{uploadId:guid}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> AbortUpload(Guid uploadId, CancellationToken ct) =>
        this.From(await _uploads.AbortAsync(uploadId, Actor, ct), "تم إلغاء الرفع");

    private ContentActor Actor => ContentActor.From(User, User.GetUserId());

    /// <summary>Upload a PDF, a ZIP, or a folder's files, and queue the import.</summary>
    /// <remarks>
    /// Multipart form. `files`: one PDF, one ZIP, or many PDFs (a folder). For a folder,
    /// send each file's path inside it — `paths[i]` for `files[i]`, e.g.
    /// `Circuits 1/Books/2026 Dr Ahmed/book.pdf` — or as the part's file name. The path is
    /// how the server places each file: `[University/Faculty/Year/Department/]Subject/
    /// Books|Slides|Sections/[2026 ][Dr|TA Name/]file.pdf`.
    ///
    /// `acknowledgeRights=true` is required: the admin confirms they have the right to use
    /// the content; who and when is recorded with the import.
    ///
    /// The type of every file is decided from its content, never its extension. A ZIP
    /// with an unsafe path, too many files, or a suspicious compression ratio is refused
    /// whole. Files that are not PDFs are listed as Skipped.
    /// </remarks>
    [HttpPost]
    [Consumes("multipart/form-data")]
    [RequestSizeLimit(FrameworkUploadCeiling)]
    [RequestFormLimits(MultipartBodyLengthLimit = FrameworkUploadCeiling)]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status413PayloadTooLarge)]
    public async Task<IActionResult> Create([FromForm] ImportUploadForm form, CancellationToken ct)
    {
        // Refuse an oversized body before the form is read to disk, when the client says its size.
        if (Request.ContentLength is long length && length > _settings.MaxUploadBytes + 1024 * 1024)
            return StatusCode(StatusCodes.Status413PayloadTooLarge,
                ApiResponse<ImportJobResponse>.Fail($"حجم الرفع أكبر من المسموح ({_settings.MaxUploadMegabytes} ميجا)", ResultCodes.TooLarge));

        var uploads = new List<UploadedFile>(form.Files.Count);
        var streams = new List<Stream>(form.Files.Count);

        try
        {
            for (var i = 0; i < form.Files.Count; i++)
            {
                var file = form.Files[i];
                var path = form.Paths is { } paths && i < paths.Count && !string.IsNullOrWhiteSpace(paths[i])
                    ? paths[i]
                    : file.FileName;

                var stream = file.OpenReadStream();
                streams.Add(stream);
                uploads.Add(new UploadedFile(path, stream, file.Length));
            }

            var request = new CreateImportRequest(
                form.AcknowledgeRights, form.UniversityId, form.FacultyId, form.StudyYearId, form.DepartmentId,
                form.TrackId, form.ChapterCount, form.LessonPages, form.ExtractImages, form.SubjectTitle,
                form.SourceType, form.ReferenceTitle, form.AcademicYear, form.InstructorName, form.InstructorRole,
                form.GenerateQuestions);

            return this.From(await _service.CreateAsync(request, uploads, Actor, ct), "تم الرفع وجاري قراءة الملفات");
        }
        finally
        {
            foreach (var stream in streams)
                await stream.DisposeAsync();
        }
    }

    /// <summary>Imports, newest first: every one for the Platform admin, their university's for a University admin.</summary>
    /// <param name="status">Optional: Queued | Processing | ReadyForReview | Approved | Failed | Cancelled.</param>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<List<ImportJobSummary>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List([FromQuery] string? status, CancellationToken ct) =>
        this.From(await _service.ListAsync(Actor, status, ct));

    /// <summary>The preview: files, where each goes (AddTo/Create), chapters and the lessons they will become.</summary>
    [HttpGet("{id:int}")]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(int id, CancellationToken ct) =>
        this.From(await _service.GetAsync(id, Actor, ct));

    /// <summary>The questions found in the PDFs (and generated, if asked for), with the answer from the book's key when it had one.</summary>
    /// <param name="unanswered">Only draft questions with no correct answer yet — the ones that cannot be activated.</param>
    /// <param name="origin">Printed | Generated.</param>
    [HttpGet("{id:int}/questions")]
    [ProducesResponseType(typeof(ApiResponse<List<ImportQuestionResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Questions(
        int id, [FromQuery] int? fileId, [FromQuery] bool unanswered = false, [FromQuery] string? origin = null, CancellationToken ct = default) =>
        this.From(await _service.GetQuestionsAsync(id, fileId, Actor, ct, unanswered, origin));

    /// <summary>Create the quizzes an approval could not (the quiz step failed after the content was committed).</summary>
    /// <remarks>
    /// Idempotent: a quiz that was created but never recorded is found, not created again.
    /// The import worker also retries on its own (`Import:MaxAutomaticQuizRetries`).
    /// </remarks>
    [HttpPost("{id:int}/retry-quizzes")]
    [ProducesResponseType(typeof(ApiResponse<ImportQuizRetryResult>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ImportQuizRetryResult>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> RetryQuizzes(int id, CancellationToken ct) =>
        this.From(await _service.RetryQuizzesAsync(id, Actor, ct), "تمت إعادة المحاولة");

    /// <summary>One page of the original: text, scanned flag, and every word's box (points, top-left origin).</summary>
    [HttpGet("{id:int}/files/{fileId:int}/pages/{page:int}")]
    [ProducesResponseType(typeof(ApiResponse<ImportPageResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Page(int id, int fileId, int page, CancellationToken ct) =>
        this.From(await _service.GetPageAsync(id, fileId, page, Actor, ct));

    /// <summary>The original PDF, for the split-screen viewer. Admins only; never under /uploads.</summary>
    [HttpGet("{id:int}/files/{fileId:int}/original")]
    // No [Produces("application/pdf")]: it would refuse the JSON body of a 404 with a 406.
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK, "application/pdf")]
    [ProducesResponseType(typeof(ApiResponse<object>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Original(int id, int fileId, CancellationToken ct)
    {
        var result = await _service.GetOriginalAsync(id, fileId, Actor, ct);

        if (!result.IsSuccess)
            return this.Failure<object>(result);

        Response.Headers.CacheControl = "private, no-store";
        return PhysicalFile(result.Value.Path, "application/pdf", result.Value.Name, enableRangeProcessing: true);
    }

    /// <summary>Fix where a file goes: subject, source type, reference title, year, instructor. Re-runs matching.</summary>
    [HttpPut("{id:int}/files/{fileId:int}")]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> UpdateFile(int id, int fileId, [FromBody] UpdateImportFileRequest request, CancellationToken ct) =>
        this.From(await _service.UpdateFileAsync(id, fileId, request, Actor, ct), "تم التعديل");

    /// <summary>Rename a chapter, move its pages, or point it at an existing chapter (`levelId`) / a new one (`clearLevel`).</summary>
    [HttpPut("{id:int}/chapters/{chapterId:int}")]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateChapter(int id, int chapterId, [FromBody] UpdateImportChapterRequest request, CancellationToken ct) =>
        this.From(await _service.UpdateChapterAsync(id, chapterId, request, Actor, ct), "تم التعديل");

    /// <summary>Split a chapter in two at a page (the page starts the new chapter).</summary>
    [HttpPost("{id:int}/chapters/{chapterId:int}/split")]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> SplitChapter(int id, int chapterId, [FromBody] SplitImportChapterRequest request, CancellationToken ct) =>
        this.From(await _service.SplitChapterAsync(id, chapterId, request, Actor, ct), "تم التقسيم");

    /// <summary>Merge chapters of one file that are next to each other.</summary>
    [HttpPost("{id:int}/chapters/merge")]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> MergeChapters(int id, [FromBody] MergeImportChaptersRequest request, CancellationToken ct) =>
        this.From(await _service.MergeChaptersAsync(id, request, Actor, ct), "تم الدمج");

    /// <summary>The full order of one file's chapters (every id, once).</summary>
    [HttpPut("{id:int}/files/{fileId:int}/chapters/order")]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> ReorderChapters(int id, int fileId, [FromBody] ReorderImportChaptersRequest request, CancellationToken ct) =>
        this.From(await _service.ReorderChaptersAsync(id, fileId, request, Actor, ct), "تم الترتيب");

    /// <summary>Drop a chapter: its pages are not imported.</summary>
    [HttpDelete("{id:int}/chapters/{chapterId:int}")]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> DeleteChapter(int id, int chapterId, CancellationToken ct) =>
        this.From(await _service.DeleteChapterAsync(id, chapterId, Actor, ct), "تم الحذف");

    /// <summary>Edit a question, set its answer "next to the page" (`correctIndex`), or discard it.</summary>
    [HttpPatch("{id:int}/questions/{questionId:int}")]
    [ProducesResponseType(typeof(ApiResponse<ImportQuestionResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> UpdateQuestion(int id, int questionId, [FromBody] UpdateImportQuestionRequest request, CancellationToken ct) =>
        this.From(await _service.UpdateQuestionAsync(id, questionId, request, Actor, ct), "تم التعديل");

    /// <summary>Approve: everything becomes Draft content. Only from ReadyForReview, once.</summary>
    /// <remarks>
    /// Validates every file's placement first and creates nothing if any is incomplete
    /// (400 naming the files). A second approval is a 409.
    /// </remarks>
    [HttpPost("{id:int}/approve")]
    [ProducesResponseType(typeof(ApiResponse<ImportApprovalResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<ImportApprovalResponse>), StatusCodes.Status409Conflict)]
    public async Task<IActionResult> Approve(int id, CancellationToken ct) =>
        this.From(await _service.ApproveAsync(id, Actor, ct), "تمت الموافقة — كل المحتوى اتعمل كمسودة");

    /// <summary>Cancel an import that was not approved. Its uploaded originals are deleted.</summary>
    [HttpPost("{id:int}/cancel")]
    [ProducesResponseType(typeof(ApiResponse<ImportJobResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Cancel(int id, CancellationToken ct) =>
        this.From(await _service.CancelAsync(id, Actor, ct), "تم إلغاء الاستيراد");

    /// <summary>Split-screen for a lesson: its blocks with their source pages, and the file to open beside them.</summary>
    [HttpGet("~/api/content/lessons/{lessonId:int}/source")]
    [ProducesResponseType(typeof(ApiResponse<LessonSourceResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<LessonSourceResponse>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> LessonSource(int lessonId, CancellationToken ct) =>
        this.From(await _service.GetLessonSourceAsync(lessonId, Actor, ct));
}

/// <summary>The multipart form of <c>POST /api/admin/imports</c>. See <see cref="CreateImportRequest"/>.</summary>
public sealed class ImportUploadForm
{
    public List<IFormFile> Files { get; set; } = [];

    /// <summary>Each file's path inside the uploaded folder, in the order of <see cref="Files"/>. Optional.</summary>
    public List<string>? Paths { get; set; }

    public bool AcknowledgeRights { get; set; }

    public int? UniversityId { get; set; }

    public int? FacultyId { get; set; }

    public int? StudyYearId { get; set; }

    public int? DepartmentId { get; set; }

    public int? TrackId { get; set; }

    public int? ChapterCount { get; set; }

    public int? LessonPages { get; set; }

    public bool ExtractImages { get; set; } = true;

    public string? SubjectTitle { get; set; }

    public string? SourceType { get; set; }

    public string? ReferenceTitle { get; set; }

    public short? AcademicYear { get; set; }

    public string? InstructorName { get; set; }

    public string? InstructorRole { get; set; }

    /// <summary>Also propose AI-generated questions from each chapter (drafts, marked Generated).</summary>
    public bool GenerateQuestions { get; set; }
}
