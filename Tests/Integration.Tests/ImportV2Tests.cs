using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AssessmentBL.Services;
using AssessmentDA.Context;
using ContentBL.Import;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shared.Assessment;
using Shared.Content;
using Shared.Users;
using Volt.TestSupport;

namespace Integration.Tests;

/// <summary>
/// The content import's second round, end to end: a scanned page read by OCR, questions
/// generated from a chapter, unanswered questions listed with their page, a quiz step
/// that fails after approval and is retried exactly once, and a resumable chunked upload.
/// The AI is scripted; everything else is the real pipeline on the real database.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class ImportV2Tests : IDisposable
{
    private readonly FlakyWriterState _writer = new();
    private readonly VoltApp? _app;

    public ImportV2Tests(TestDatabase db)
    {
        if (!string.IsNullOrWhiteSpace(db.ConnectionString))
            _app = new VoltApp(db.ConnectionString,
                new Dictionary<string, string?> { ["Import:UploadChunkMegabytes"] = "1", ["Import:MaxUploadMegabytes"] = "5" },
                services =>
                {
                    services.RemoveAll<IImportAiServices>();
                    services.AddScoped<IImportAiServices, ScriptedAi>();

                    services.RemoveAll<IImportedQuestionWriter>();
                    services.AddScoped<IImportedQuestionWriter>(sp =>
                        new FlakyWriter(ActivatorUtilities.CreateInstance<ImportedQuestionWriter>(sp), _writer));
                });
    }

    public void Dispose() => _app?.Dispose();

    private VoltApp App => _app!;

    private async Task<(int University, int Year, ApiClient Admin)> CampusAsync()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var university = await platform.CreateAsync("/api/admin/academics/universities",
            new { code = $"v2-{Guid.NewGuid():N}"[..30], name = "Import V2 U" });
        var faculty = await platform.CreateAsync($"/api/admin/academics/universities/{university}/faculties", new { name = "Engineering" });
        var year = await platform.CreateAsync($"/api/admin/academics/faculties/{faculty}/years", new { kind = "Third", hasDepartments = false });

        var candidate = await App.SignInAsync(AppRoles.Parent, email: $"{Guid.NewGuid():N}@v2.test");
        var email = (await candidate.GetAsync("/api/users/me")).Data.GetProperty("email").GetString();
        await platform.OkAsync(HttpMethod.Post, $"/api/admin/academics/universities/{university}/admins", new { email });

        return (university, year, App.ClientFor(candidate.UserId, AppRoles.UniversityAdmin));
    }

    private static byte[] BookWithAScannedPage() => TestPdf.Build(
        [
            [
                "Chapter 1 Basics",
                "Resistance opposes the flow of current in a circuit, and it is measured in ohms by an ohmmeter.",
                "Every conductor has some resistance that depends on its material, its length and its cross section.",
                "A longer wire has more resistance, and a thicker wire has less, because current has more room to flow.",
                "Copper is used for wires because its resistance is low, so little energy is lost as heat on the way.",
                "Resistors are parts made to have a known resistance; they limit current and divide voltage in circuits.",
                "1. What is the unit of resistance?", "a) Volt", "b) Ohm", "c) Ampere"
            ],
            []   // a scanned page: a picture and no text
        ],
        imagePages: new HashSet<int> { 2 });

    private async Task ProcessAsync()
    {
        using var scope = App.Services.CreateScope();
        var processor = scope.ServiceProvider.GetRequiredService<ImportProcessor>();

        while (await processor.ProcessNextAsync(CancellationToken.None))
        {
        }
    }

    private static async Task<(HttpStatusCode Status, JsonElement Data)> UploadAsync(ApiClient client, byte[] pdf, Dictionary<string, string> fields)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(pdf), "files", "Signals/Books/Main (2026, Dr A)/book.pdf");

        foreach (var (key, value) in fields)
            form.Add(new StringContent(value), key);

        using var response = await client.Http.PostAsync("/api/admin/imports", form);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement.Clone();

        return (response.StatusCode, root.TryGetProperty("data", out var data) ? data : root);
    }

    [SqlFact]
    public async Task OcrGeneratedQuestionsUnansweredListAndQuizRetry()
    {
        var (university, year, admin) = await CampusAsync();

        var (status, queued) = await UploadAsync(admin, BookWithAScannedPage(), new Dictionary<string, string>
        {
            ["acknowledgeRights"] = "true",
            ["universityId"] = university.ToString(),
            ["studyYearId"] = year.ToString(),
            ["generateQuestions"] = "true"
        });
        Assert.True(status == HttpStatusCode.OK, queued.ToString());
        var id = queued.GetProperty("id").GetInt32();

        await ProcessAsync();

        var (_, preview) = await admin.GetAsync($"/api/admin/imports/{id}");
        Assert.Equal("ReadyForReview", preview.GetProperty("status").GetString());
        var fileId = preview.GetProperty("files")[0].GetProperty("id").GetInt32();

        // ---- OCR: the scanned page has text now, marked as read by OCR
        var (_, page) = await admin.GetAsync($"/api/admin/imports/{id}/files/{fileId}/pages/2");
        Assert.Equal("Ocr", page.GetProperty("textSource").GetString());
        Assert.Equal("ScriptedOcr", page.GetProperty("ocrProvider").GetString());
        Assert.Contains("read by OCR", page.GetProperty("text").GetString());

        // ---- generated questions, marked as such, answer from the AI
        var (_, generated) = await admin.GetAsync($"/api/admin/imports/{id}/questions?origin=Generated");
        var question = Assert.Single(generated.EnumerateArray());
        Assert.Equal("Ai", question.GetProperty("answerSource").GetString());

        // ---- the unanswered printed question is listed with its page, and filterable
        var unanswered = preview.GetProperty("unansweredQuestions").EnumerateArray().ToList();
        Assert.Single(unanswered);
        Assert.Equal(1, unanswered[0].GetProperty("pageNumber").GetInt32());
        Assert.Equal(1, (await admin.GetAsync($"/api/admin/imports/{id}/questions?unanswered=true")).Data.GetArrayLength());

        // ---- the quiz step fails once after approval: content committed, failure recorded
        _writer.FailuresLeft = 1;

        var (approved, approval) = await admin.PostAsync($"/api/admin/imports/{id}/approve");
        Assert.True(approved == HttpStatusCode.OK, approval.ToString());
        Assert.True(approval.GetProperty("quizCreationFailed").GetBoolean());
        Assert.Equal(unanswered.Count, approval.GetProperty("questionsWithoutAnswer").GetInt32());

        (_, preview) = await admin.GetAsync($"/api/admin/imports/{id}");
        Assert.True(preview.TryGetProperty("quizCreationError", out _));

        // ---- retried: created once; retrying again creates nothing more
        var (retried, retry) = await admin.PostAsync($"/api/admin/imports/{id}/retry-quizzes");
        Assert.True(retried == HttpStatusCode.OK, retry.ToString());
        Assert.True(retry.GetProperty("completed").GetBoolean());
        Assert.Equal(2, retry.GetProperty("questionsCreated").GetInt32());

        (_, retry) = await admin.PostAsync($"/api/admin/imports/{id}/retry-quizzes");
        Assert.Equal(0, retry.GetProperty("questionsCreated").GetInt32());

        using var scope = App.Services.CreateScope();
        var quizzes = await scope.ServiceProvider.GetRequiredService<AssessmentDbContext>().Quizzes
            .Where(q => q.ImportKey != null && q.ImportKey.StartsWith($"import:{id}:"))
            .Include(q => q.Questions)
            .ToListAsync();

        var quiz = Assert.Single(quizzes);
        Assert.Equal(2, quiz.Questions.Count);
        Assert.False(quiz.IsActive);
    }

    [SqlFact]
    public async Task ALargeFileArrivesInChunks_ResumesAfterAGap_AndBecomesAnImport()
    {
        var (university, year, admin) = await CampusAsync();
        var elsewhere = (await CampusAsync()).Admin;
        var pdf = BookWithAScannedPage();

        // Too large for this server: refused before a byte is sent.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await admin.PostAsync("/api/admin/imports/uploads", new { fileName = "huge.zip", totalBytes = 50L * 1024 * 1024 })).Status);

        var (opened, upload) = await admin.PostAsync("/api/admin/imports/uploads", new { fileName = "book.pdf", totalBytes = (long)pdf.Length });
        Assert.True(opened == HttpStatusCode.OK, upload.ToString());
        var id = upload.GetProperty("id").GetString();

        Assert.Equal(HttpStatusCode.NotFound, (await elsewhere.GetAsync($"/api/admin/imports/uploads/{id}")).Status);

        var half = pdf.Length / 2;
        Assert.Equal(HttpStatusCode.OK, await PutChunkAsync(admin, id!, 0, pdf[..half]));

        // A chunk at the wrong offset (a retry of the first one) is refused, nothing written twice.
        Assert.Equal(HttpStatusCode.Conflict, await PutChunkAsync(admin, id!, 0, pdf[..half]));

        var (_, state) = await admin.GetAsync($"/api/admin/imports/uploads/{id}");
        Assert.Equal(half, state.GetProperty("receivedBytes").GetInt64());

        // Not complete yet.
        Assert.Equal(HttpStatusCode.Conflict,
            (await admin.PostAsync($"/api/admin/imports/uploads/{id}/complete", new { acknowledgeRights = true, universityId = university, studyYearId = year })).Status);

        Assert.Equal(HttpStatusCode.OK, await PutChunkAsync(admin, id!, half, pdf[half..]));

        // "Complete" pressed twice at once: one import, never two.
        var complete = new { acknowledgeRights = true, universityId = university, studyYearId = year, subjectTitle = "Signals" };
        var raced = await Task.WhenAll(
            admin.PostAsync($"/api/admin/imports/uploads/{id}/complete", complete),
            admin.PostAsync($"/api/admin/imports/uploads/{id}/complete", complete));

        Assert.Single(raced, r => r.Status == HttpStatusCode.Conflict);
        var (completed, job) = Assert.Single(raced, r => r.Status != HttpStatusCode.Conflict);
        Assert.True(completed == HttpStatusCode.OK, job.ToString());
        Assert.Equal("Queued", job.GetProperty("status").GetString());
        Assert.Equal("pdf", job.GetProperty("sourceKind").GetString());

        (_, state) = await admin.GetAsync($"/api/admin/imports/uploads/{id}");
        Assert.Equal("Complete", state.GetProperty("status").GetString());
        Assert.Equal(job.GetProperty("id").GetInt32(), state.GetProperty("importId").GetInt32());
    }

    private static async Task<HttpStatusCode> PutChunkAsync(ApiClient client, string id, long offset, byte[] bytes)
    {
        var content = new ByteArrayContent(bytes);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");

        using var response = await client.Http.PutAsync($"/api/admin/imports/uploads/{id}?offset={offset}", content);
        return response.StatusCode;
    }

    // ======================================================================= fakes

    private sealed class ScriptedAi : IImportAiServices
    {
        public bool CanReadScannedPages => true;

        public bool CanGenerateQuestions => true;

        public Task<ImportOcrResult?> ReadPageAsync(byte[] image, string mediaType, CancellationToken cancellationToken = default) =>
            Task.FromResult<ImportOcrResult?>(new ImportOcrResult("Ohm's law relates voltage and current.\nThis page was read by OCR.", "ScriptedOcr"));

        public Task<IReadOnlyList<ImportGeneratedQuestion>> GenerateQuestionsAsync(
            ImportQuestionGenerationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<ImportGeneratedQuestion>>(
            [
                new("What opposes the flow of current?", "MultipleChoice", ["Resistance", "Voltage", "Power", "Charge"], 0,
                    "Resistance opposes the flow of current")
            ]);
    }

    private sealed class FlakyWriterState
    {
        public int FailuresLeft { get; set; }
    }

    private sealed class FlakyWriter : IImportedQuestionWriter
    {
        private readonly IImportedQuestionWriter _inner;
        private readonly FlakyWriterState _state;

        public FlakyWriter(IImportedQuestionWriter inner, FlakyWriterState state)
        {
            _inner = inner;
            _state = state;
        }

        public Task<ImportedQuizResult> CreateDraftLessonQuizAsync(
            int lessonId, string title, IReadOnlyList<ImportedQuestion> questions, string? importKey = null,
            CancellationToken cancellationToken = default)
        {
            if (_state.FailuresLeft > 0)
            {
                _state.FailuresLeft--;
                throw new InvalidOperationException("Simulated Assessment outage.");
            }

            return _inner.CreateDraftLessonQuizAsync(lessonId, title, questions, importKey, cancellationToken);
        }
    }
}
