using System.Net;
using System.Text.Json;
using Shared.Users;


namespace Integration.Tests;

/// <summary>
/// Rules the documentation review found unenforced, now enforced — each pinned through
/// the real HTTP pipeline:
///
/// * an Archived university is closed to new content;
/// * only a staff (Parent) account can be appointed University admin, never a learner's;
/// * another university's lesson, chapter or content block answers 404 on WRITES too;
/// * a Parent or admin account is told the university catalogue is not for it (403),
///   not to "choose an account type" it can never choose (409).
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class HardeningTests : IDisposable
{
    private readonly VoltApp? _app;

    public HardeningTests(TestDatabase db)
    {
        if (!string.IsNullOrWhiteSpace(db.ConnectionString))
            _app = new VoltApp(db.ConnectionString);
    }

    public void Dispose() => _app?.Dispose();

    private VoltApp App => _app!;

    [SqlFact]
    public async Task UnauthorisedAndForbiddenAnswerInTheSameEnvelopeAsEveryOtherFailure()
    {
        // No token: 401 with a body the app can show, and the standard challenge header.
        using var anonymous = App.CreateClient();
        var noToken = await anonymous.GetAsync("/api/users/me");

        Assert.Equal(HttpStatusCode.Unauthorized, noToken.StatusCode);
        Assert.Contains("Bearer", noToken.Headers.WwwAuthenticate.ToString());
        using (var body = JsonDocument.Parse(await noToken.Content.ReadAsStringAsync()))
        {
            Assert.False(body.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("غير مصرح لك بالوصول", body.RootElement.GetProperty("message").GetString());
            Assert.Equal("Unauthorized", body.RootElement.GetProperty("code").GetString());
        }

        // A learner on an admin route: 403, same envelope.
        var learner = await App.SignInAsync(AppRoles.Child);
        var forbidden = await learner.Http.GetAsync("/api/admin/users");

        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using (var body = JsonDocument.Parse(await forbidden.Content.ReadAsStringAsync()))
        {
            Assert.False(body.RootElement.GetProperty("success").GetBoolean());
            Assert.Equal("ليس لديك صلاحية", body.RootElement.GetProperty("message").GetString());
            Assert.Equal("Forbidden", body.RootElement.GetProperty("code").GetString());
        }
    }

    private static async Task<(int University, int Faculty, int Year, int Subject, int Chapter, int Lesson)> CampusAsync(ApiClient platform)
    {
        var university = await platform.CreateAsync("/api/admin/academics/universities",
            new { code = $"h-{Guid.NewGuid():N}"[..30], name = "Hardening U" });
        var faculty = await platform.CreateAsync($"/api/admin/academics/universities/{university}/faculties", new { name = "Engineering" });
        var year = await platform.CreateAsync($"/api/admin/academics/faculties/{faculty}/years", new { kind = "Third", hasDepartments = false });
        var subject = await platform.CreateAsync($"/api/admin/academics/years/{year}/subjects", new { title = "Signals" });
        var book = await platform.CreateAsync($"/api/admin/academics/subjects/{subject}/references",
            new { sourceType = "book", title = "Signals and Systems" });
        var chapter = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 1", trackId = subject });
        var lesson = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Sampling", referenceId = book });

        return (university, faculty, year, subject, chapter, lesson);
    }

    [SqlFact]
    public async Task AnArchivedUniversityIsClosedToNewContent()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var u = await CampusAsync(platform);

        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/universities/{u.University}/status", new { status = "Archived" });

        Assert.Equal(HttpStatusCode.Conflict,
            (await platform.PostAsync($"/api/admin/academics/universities/{u.University}/faculties", new { name = "Science" })).Status);
        Assert.Equal(HttpStatusCode.Conflict,
            (await platform.PostAsync($"/api/admin/academics/faculties/{u.Faculty}/years", new { kind = "Fourth" })).Status);
        Assert.Equal(HttpStatusCode.Conflict,
            (await platform.PostAsync($"/api/admin/academics/years/{u.Year}/subjects", new { title = "Control" })).Status);
        Assert.Equal(HttpStatusCode.Conflict,
            (await platform.PostAsync($"/api/admin/academics/subjects/{u.Subject}/references", new { sourceType = "slides", title = "Lectures" })).Status);

        // Back to Active: open again.
        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/universities/{u.University}/status", new { status = "Active" });
        await platform.CreateAsync($"/api/admin/academics/universities/{u.University}/faculties", new { name = "Science" });
    }

    [SqlFact]
    public async Task OnlyAStaffAccountCanBeAppointedUniversityAdmin()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var u = await CampusAsync(platform);

        var student = await App.SignInAsync(AppRoles.Child, "UniversityStudent", email: $"{Guid.NewGuid():N}@student.test", age: 20);
        var email = (await student.GetAsync("/api/users/me")).Data.GetProperty("email").GetString();

        var (status, _) = await platform.PostAsync($"/api/admin/academics/universities/{u.University}/admins", new { email });
        Assert.NotEqual(HttpStatusCode.OK, status);

        // The student's account is untouched: still a learner.
        Assert.Equal(HttpStatusCode.OK, (await student.GetAsync("/api/academics/universities")).Status);
    }

    [SqlFact]
    public async Task AnotherUniversitysContentIs404OnWritesToo()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var mine = await CampusAsync(platform);
        var other = await CampusAsync(platform);

        var candidate = await App.SignInAsync(AppRoles.Parent, email: $"{Guid.NewGuid():N}@uni.test");
        var email = (await candidate.GetAsync("/api/users/me")).Data.GetProperty("email").GetString();
        await platform.OkAsync(HttpMethod.Post, $"/api/admin/academics/universities/{mine.University}/admins", new { email });
        var admin = App.ClientFor(candidate.UserId, AppRoles.UniversityAdmin);

        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PutAsync($"/api/content/lessons/{other.Lesson}", new { levelId = other.Chapter, title = "Hacked" })).Status);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PatchAsync($"/api/content/lessons/{other.Lesson}/publish", new { isPublished = true })).Status);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PostAsync("/api/content/lessons", new { levelId = other.Chapter, title = "Planted" })).Status);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PutAsync($"/api/content/levels/{other.Chapter}", new { title = "Hacked" })).Status);
        Assert.Equal(HttpStatusCode.NotFound,
            (await admin.PostAsync($"/api/content/lessons/{other.Lesson}/contents", new { contentTypeId = 1, content = "x" })).Status);

        // Their own: allowed.
        await admin.OkAsync(HttpMethod.Put, $"/api/content/levels/{mine.Chapter}", new { title = "Chapter 1: Basics" });
    }

    [SqlFact]
    public async Task AMissingFacultyYearOrDepartmentIs404_EvenForThePlatformAdmin()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        const int missing = 987654;

        Assert.Equal(HttpStatusCode.NotFound, (await platform.GetAsync($"/api/admin/academics/faculties/{missing}/years")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await platform.PostAsync($"/api/admin/academics/faculties/{missing}/years", new { kind = "First" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await platform.GetAsync($"/api/admin/academics/years/{missing}/departments")).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await platform.PostAsync($"/api/admin/academics/years/{missing}/subjects", new { title = "Ghost" })).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await platform.PutAsync($"/api/admin/academics/departments/{missing}", new { name = "Ghost" })).Status);
    }

    [SqlFact]
    public async Task AParentIsToldTheCatalogueIsNotForThem_NotToChooseAnAccountType()
    {
        var parent = await App.SignInAsync(AppRoles.Parent);
        var newcomer = await App.SignInAsync(AppRoles.Child, accountType: null, age: 20);

        Assert.Equal(HttpStatusCode.Forbidden, (await parent.GetAsync("/api/academics/universities")).Status);
        Assert.Equal(HttpStatusCode.Conflict, (await newcomer.GetAsync("/api/academics/universities")).Status);
    }
}
