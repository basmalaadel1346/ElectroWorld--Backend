using System.Net;
using System.Text.Json;
using ContentDA.Context;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Shared.Users;
using UsersDA.Context;

namespace Integration.Tests;

/// <summary>
/// The account-type follow-ups (migration 013), through the real HTTP pipeline:
///
/// * a 15-year-old fits the Child type — the age gap is closed, and a configuration
///   that reopens it does not start;
/// * every change of type — the learner's own and an admin's — is in the history, in
///   the same transaction as the change;
/// * an admin's change ends the old type's current track, so the app asks for a new
///   one, while every enrolment and all progress stay;
/// * the Platform admin can list and filter accounts, and nobody else can.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AccountTypeTests : IDisposable
{
    private readonly VoltApp? _app;

    public AccountTypeTests(TestDatabase db)
    {
        if (!string.IsNullOrWhiteSpace(db.ConnectionString))
            _app = new VoltApp(db.ConnectionString);
    }

    public void Dispose() => _app?.Dispose();

    private VoltApp App => _app!;

    // ======================================================================= fixture data

    /// <summary>A published subject with one published book lesson in one chapter.</summary>
    private sealed record Campus(int University, int Faculty, int Year, int Subject, int Book, int Chapter, int Lesson);

    private static async Task<Campus> CampusAsync(ApiClient platform)
    {
        var university = await platform.CreateAsync("/api/admin/academics/universities",
            new { code = $"at-{Guid.NewGuid():N}"[..30], name = "Account Type U" });
        var faculty = await platform.CreateAsync($"/api/admin/academics/universities/{university}/faculties", new { name = "Engineering" });
        var year = await platform.CreateAsync($"/api/admin/academics/faculties/{faculty}/years", new { kind = "First", hasDepartments = false });
        var subject = await platform.CreateAsync($"/api/admin/academics/years/{year}/subjects", new { title = "Electric Circuits 1" });
        var book = await platform.CreateAsync($"/api/admin/academics/subjects/{subject}/references",
            new { sourceType = "book", title = "Circuit Analysis" });
        var chapter = await platform.CreateAsync("/api/content/levels", new { title = "Chapter 1", trackId = subject });
        var lesson = await platform.CreateAsync("/api/content/lessons", new { levelId = chapter, title = "Ohm's law", referenceId = book });

        await platform.OkAsync(HttpMethod.Patch, $"/api/content/lessons/{lesson}/publish", new { isPublished = true });
        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/references/{book}/status", new { status = "Published" });
        await platform.OkAsync(HttpMethod.Patch, $"/api/admin/academics/subjects/{subject}/status", new { status = "Published" });

        return new Campus(university, faculty, year, subject, book, chapter, lesson);
    }

    private static async Task<List<JsonElement>> HistoryAsync(ApiClient platform, Guid userId)
    {
        var (status, data) = await platform.GetAsync($"/api/admin/users/{userId}/account-type/history");
        Assert.True(status == HttpStatusCode.OK, $"history → {(int)status}: {data}");
        return data.EnumerateArray().ToList();
    }

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private async Task<int> CurrentEnrolmentRowsAsync(Guid userId)
    {
        using var scope = App.Services.CreateScope();
        var content = scope.ServiceProvider.GetRequiredService<ContentDbContext>();

        return await content.LearnerEnrollments.CountAsync(e => e.UserId == userId && e.IsCurrent);
    }

    private async Task<(int Lessons, int Chapters, int Enrolments)> ProgressRowsAsync(Guid userId)
    {
        using var scope = App.Services.CreateScope();
        var content = scope.ServiceProvider.GetRequiredService<ContentDbContext>();

        return (await content.LearningProgresses.CountAsync(p => p.UserId == userId),
                await content.ChapterCompletions.CountAsync(c => c.UserId == userId),
                await content.LearnerEnrollments.CountAsync(e => e.UserId == userId));
    }

    // ======================================================================= the age gap

    [SqlFact]
    public async Task AFifteenYearOldCanChooseChild_AndTheBoundaryHoldsBothWays()
    {
        var fifteen = await App.SignInAsync(AppRoles.Child, accountType: null, age: 15);

        var (status, profile) = await fifteen.PutAsync("/api/users/me/account-type", new { accountType = "Child" });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Child", profile.GetProperty("accountType").GetString());
        Assert.False(profile.GetProperty("accountTypeRequired").GetBoolean());

        // 15 is still not a university student, and 16 is no longer a child.
        var alsoFifteen = await App.SignInAsync(AppRoles.Child, accountType: null, age: 15);
        Assert.Equal(HttpStatusCode.BadRequest,
            (await alsoFifteen.PutAsync("/api/users/me/account-type", new { accountType = "UniversityStudent" })).Status);

        var sixteen = await App.SignInAsync(AppRoles.Child, accountType: null, age: 16);
        var (refused, _) = await sixteen.PutAsync("/api/users/me/account-type", new { accountType = "Child" });
        Assert.Equal(HttpStatusCode.BadRequest, refused);
        await sixteen.OkAsync(HttpMethod.Put, "/api/users/me/account-type", new { accountType = "UniversityStudent" });
    }

    [SqlFact]
    public void AConfigurationWithAnAgeGap_DoesNotStart()
    {
        using var gapped = App.WithWebHostBuilder(b => b.UseSetting("Users:ChildMaxAge", "13"));

        var thrown = Assert.ThrowsAny<Exception>(() => gapped.CreateClient());

        var validation = Flatten(thrown).OfType<OptionsValidationException>().FirstOrDefault();
        Assert.True(validation is not null, $"Expected an OptionsValidationException, got: {thrown}");
        Assert.Contains("Ages 14–15 fit no account type", validation!.Message);

        static IEnumerable<Exception> Flatten(Exception e)
        {
            yield return e;
            if (e is AggregateException aggregate)
                foreach (var inner in aggregate.InnerExceptions.SelectMany(Flatten))
                    yield return inner;
            else if (e.InnerException is not null)
                foreach (var inner in Flatten(e.InnerException))
                    yield return inner;
        }
    }

    // ======================================================================= the history

    [SqlFact]
    public async Task EveryChangeIsInTheHistory_TheLearnersAndTheAdmins_NewestFirst()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var learner = await App.SignInAsync(AppRoles.Child, accountType: null, age: null);

        Assert.Empty(await HistoryAsync(platform, learner.UserId));

        // The learner's own choice, through the start screen (it fixes the account type too).
        await learner.OkAsync(HttpMethod.Put, "/api/content/learner-type", new { learnerType = "Child" });

        var first = Assert.Single(await HistoryAsync(platform, learner.UserId));
        Assert.Equal("SelfChoice", Text(first, "source"));
        Assert.Null(Text(first, "previousType"));
        Assert.Equal("Child", Text(first, "newType"));
        Assert.Null(Text(first, "reason"));
        Assert.Equal(learner.UserId, first.GetProperty("changedByUserId").GetGuid());

        // An override without a reason, or with one too long to keep, changes nothing.
        Assert.Equal(HttpStatusCode.BadRequest, (await platform.PutAsync($"/api/admin/users/{learner.UserId}/account-type",
            new { accountType = "UniversityStudent", reason = "   " })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await platform.PutAsync($"/api/admin/users/{learner.UserId}/account-type",
            new { accountType = "UniversityStudent", reason = new string('x', 501) })).Status);
        Assert.Single(await HistoryAsync(platform, learner.UserId));

        // Support's change, with its reason.
        var (status, changed) = await platform.PutAsync($"/api/admin/users/{learner.UserId}/account-type",
            new { accountType = "UniversityStudent", reason = "  In first year of engineering; confirmed with the parent.  " });
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("UniversityStudent", changed.GetProperty("accountType").GetString());

        // The same type again: nothing changes, no row.
        await platform.OkAsync(HttpMethod.Put, $"/api/admin/users/{learner.UserId}/account-type",
            new { accountType = "UniversityStudent", reason = "double click" });

        var history = await HistoryAsync(platform, learner.UserId);
        Assert.Equal(2, history.Count);

        var latest = history[0];
        Assert.Equal("AdminOverride", Text(latest, "source"));
        Assert.Equal("Child", Text(latest, "previousType"));
        Assert.Equal("UniversityStudent", Text(latest, "newType"));
        Assert.Equal("In first year of engineering; confirmed with the parent.", Text(latest, "reason"));
        Assert.Equal(platform.UserId, latest.GetProperty("changedByUserId").GetGuid());
        Assert.Equal("Test Admin", Text(latest, "changedByName"));
        Assert.True(latest.GetProperty("changedAt").GetDateTime() >= history[1].GetProperty("changedAt").GetDateTime());
        Assert.Equal("SelfChoice", Text(history[1], "source"));

        // The account row agrees with its latest history row.
        using var scope = App.Services.CreateScope();
        var users = scope.ServiceProvider.GetRequiredService<UsersDbContext>();
        var row = await users.Users.AsNoTracking().SingleAsync(u => u.Id == learner.UserId);
        Assert.Equal("UniversityStudent", row.AccountType);
        Assert.Equal(platform.UserId, row.AccountTypeSetByUserId);

        // An account that does not exist is a 404.
        Assert.Equal(HttpStatusCode.NotFound,
            (await platform.GetAsync($"/api/admin/users/{Guid.NewGuid()}/account-type/history")).Status);
    }

    // ======================================================================= enrolments

    [SqlFact]
    public async Task AnOverrideEndsTheOldTrack_AsksForANewOne_AndKeepsEveryProgressRow()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var campus = await CampusAsync(platform);

        // Age unknown, so either type fits and the admin may switch both ways.
        var student = await App.SignInAsync(AppRoles.Child, accountType: null, age: null);
        await student.OkAsync(HttpMethod.Put, "/api/users/me/account-type", new { accountType = "UniversityStudent" });
        await student.OkAsync(HttpMethod.Put, "/api/academics/me/profile",
            new { universityId = campus.University, facultyId = campus.Faculty, studyYearId = campus.Year });
        await student.OkAsync(HttpMethod.Put, $"/api/academics/me/subjects/{campus.Subject}", new { referenceId = campus.Book });
        await student.OkAsync(HttpMethod.Post, $"/api/content/lessons/{campus.Lesson}/progress");

        var (_, me) = await student.GetAsync("/api/academics/me");
        Assert.False(me.GetProperty("trackSelectionRequired").GetBoolean());
        Assert.Equal(campus.Subject, me.GetProperty("current").GetProperty("subjectId").GetInt32());
        Assert.Equal(HttpStatusCode.OK, (await student.GetAsync("/api/content/chapters")).Status);

        var before = await ProgressRowsAsync(student.UserId);
        Assert.Equal((1, 1, 1), before);

        // Support makes the account a Child account.
        await platform.OkAsync(HttpMethod.Put, $"/api/admin/users/{student.UserId}/account-type",
            new { accountType = "Child", reason = "Registered by mistake; the learner is 12." });

        // The start screen asks for a track, and offers only the kids option.
        var (_, options) = await student.GetAsync("/api/content/learner-type");
        Assert.True(options.GetProperty("trackSelectionRequired").GetBoolean());
        Assert.False(options.TryGetProperty("current", out _));
        Assert.Equal(new[] { "Child" },
            options.GetProperty("learnerTypes").EnumerateArray().Select(o => o.GetProperty("learnerType").GetString()));

        // The university home says the same, and still lists the subject with its progress.
        (_, me) = await student.GetAsync("/api/academics/me");
        Assert.True(me.GetProperty("trackSelectionRequired").GetBoolean());
        Assert.False(me.TryGetProperty("current", out _));
        var kept = Assert.Single(me.GetProperty("enrollments").EnumerateArray());
        Assert.False(kept.GetProperty("isCurrent").GetBoolean());
        Assert.Equal(1, kept.GetProperty("chaptersCompleted").GetInt32());

        // Nothing opens on the old track: no map without a choice, and no switching back into it.
        Assert.Equal(HttpStatusCode.BadRequest, (await student.GetAsync("/api/content/chapters")).Status);
        Assert.Equal(HttpStatusCode.Conflict,
            (await student.PutAsync($"/api/content/learner-type/current/{campus.Subject}", new { })).Status);

        // The enrolment step really ran (the reads above would hide it if it had not), and
        // not one row was deleted.
        Assert.Equal(0, await CurrentEnrolmentRowsAsync(student.UserId));
        Assert.Equal(before, await ProgressRowsAsync(student.UserId));
        var (_, completed) = await student.GetAsync("/api/content/progress");
        Assert.Contains(campus.Lesson, completed.EnumerateArray().Select(e => e.GetInt32()));

        // Switched back, the student picks the subject again and finds the chapter still complete.
        await platform.OkAsync(HttpMethod.Put, $"/api/admin/users/{student.UserId}/account-type",
            new { accountType = "UniversityStudent", reason = "Confirmed: first-year engineering student." });
        (_, me) = await student.GetAsync("/api/academics/me");
        Assert.True(me.GetProperty("trackSelectionRequired").GetBoolean());

        await student.OkAsync(HttpMethod.Put, $"/api/academics/me/subjects/{campus.Subject}", new { referenceId = campus.Book });

        (_, me) = await student.GetAsync("/api/academics/me");
        Assert.False(me.GetProperty("trackSelectionRequired").GetBoolean());
        Assert.Equal(1, me.GetProperty("current").GetProperty("chaptersCompleted").GetInt32());

        var (_, map) = await student.GetAsync($"/api/content/chapters?trackId={campus.Subject}");
        Assert.True(map.GetProperty("chapters")[0].GetProperty("isCompleted").GetBoolean());
        Assert.Equal(before, await ProgressRowsAsync(student.UserId));

        Assert.Equal(3, (await HistoryAsync(platform, student.UserId)).Count);
    }

    [SqlFact]
    public async Task AStaleCurrentTrackOfTheOtherType_ReadsAsNoTrack_EvenIfTheTransitionNeverRan()
    {
        // A learner on the kids ladder…
        var learner = await App.SignInAsync(AppRoles.Child, accountType: null, age: null);
        await learner.OkAsync(HttpMethod.Put, "/api/content/learner-type", new { learnerType = "Child" });

        var (_, options) = await learner.GetAsync("/api/content/learner-type");
        Assert.False(options.GetProperty("trackSelectionRequired").GetBoolean());
        var kidsTrack = options.GetProperty("current").GetProperty("trackId").GetInt32();

        // …whose account type changes behind the enrolment step's back, as if it had failed
        // after the override committed.
        using (var scope = App.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UsersDbContext>();
            await users.Users.Where(u => u.Id == learner.UserId)
                .ExecuteUpdateAsync(s => s.SetProperty(u => u.AccountType, "UniversityStudent"));
        }

        // Still current in the database, but every read says "choose a track".
        (_, options) = await learner.GetAsync("/api/content/learner-type");
        Assert.True(options.GetProperty("trackSelectionRequired").GetBoolean());
        Assert.False(options.TryGetProperty("current", out _));

        var (_, enrolments) = await learner.GetAsync("/api/content/learner-type/enrollments");
        var kids = Assert.Single(enrolments.EnumerateArray());
        Assert.Equal(kidsTrack, kids.GetProperty("trackId").GetInt32());
        Assert.False(kids.GetProperty("isCurrent").GetBoolean());

        var (_, me) = await learner.GetAsync("/api/academics/me");
        Assert.True(me.GetProperty("trackSelectionRequired").GetBoolean());

        Assert.Equal(HttpStatusCode.BadRequest, (await learner.GetAsync("/api/content/chapters")).Status);
    }

    // ======================================================================= the admin list

    [SqlFact]
    public async Task ThePlatformAdminListsAndFiltersAccounts_NewestFirst_InPages()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var marker = $"list{Guid.NewGuid():N}"[..16];

        async Task<ApiClient> Make(string role, string? accountType, int n) =>
            await App.SignInAsync(role, accountType, email: $"{marker}-{n}@list.test", age: accountType == "Child" ? 10 : 20);

        var created = new List<ApiClient>
        {
            await Make(AppRoles.Child, "UniversityStudent", 1),
            await Make(AppRoles.Child, "UniversityStudent", 2),
            await Make(AppRoles.Child, "UniversityStudent", 3),
            await Make(AppRoles.Child, "Child", 4),
            await Make(AppRoles.Child, "Child", 5),
            await Make(AppRoles.Child, null, 6),
            await Make(AppRoles.Parent, null, 7)
        };

        // One of them is deactivated; and creation times are made distinct and known.
        using (var scope = App.Services.CreateScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UsersDbContext>();
            var start = DateTime.UtcNow.AddMinutes(-30);

            for (var i = 0; i < created.Count; i++)
            {
                var id = created[i].UserId;
                var at = start.AddMinutes(i);
                await users.Users.Where(u => u.Id == id).ExecuteUpdateAsync(s => s.SetProperty(u => u.CreatedAt, at));
            }

            var inactive = created[4].UserId;
            await users.Users.Where(u => u.Id == inactive).ExecuteUpdateAsync(s => s.SetProperty(u => u.IsActive, false));
        }

        async Task<JsonElement> ListAsync(string query)
        {
            var (status, data) = await platform.GetAsync($"/api/admin/users?search={marker}&{query}");
            Assert.True(status == HttpStatusCode.OK, $"list {query} → {(int)status}: {data}");
            return data;
        }

        static List<Guid> Ids(JsonElement page) =>
            page.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList();

        var all = await ListAsync("");
        Assert.Equal(7, all.GetProperty("totalCount").GetInt32());
        // Newest first: the last one created leads.
        Assert.Equal(created.Select(c => c.UserId).Reverse(), Ids(all));

        var first = all.GetProperty("items")[0];
        Assert.Equal($"{marker}-7@list.test", Text(first, "email"));
        Assert.Equal("Parent", Text(first, "role"));
        Assert.False(first.TryGetProperty("accountType", out _));
        Assert.Equal(20, first.GetProperty("age").GetInt32());
        Assert.True(first.GetProperty("isActive").GetBoolean());
        Assert.True(first.TryGetProperty("createdAt", out _));
        Assert.True(first.TryGetProperty("fullName", out _));

        var university = all.GetProperty("items").EnumerateArray().First(i => Text(i, "accountType") == "UniversityStudent");
        Assert.True(university.TryGetProperty("accountTypeChosenAt", out _));

        Assert.Equal(3, (await ListAsync("accountType=universitystudent")).GetProperty("totalCount").GetInt32());
        Assert.Equal(2, (await ListAsync("accountType=Child")).GetProperty("totalCount").GetInt32());
        Assert.Equal(2, (await ListAsync("accountType=none")).GetProperty("totalCount").GetInt32());
        Assert.Equal(new[] { created[5].UserId }, Ids(await ListAsync("accountType=none&role=Child")));
        Assert.Equal(new[] { created[6].UserId }, Ids(await ListAsync("role=parent")));
        Assert.Equal(new[] { created[4].UserId }, Ids(await ListAsync("isActive=false")));
        Assert.Equal(1, (await ListAsync("accountType=Child&isActive=true")).GetProperty("totalCount").GetInt32());

        // Pages of 3: 3 + 3 + 1, no account twice, none missing, still newest first.
        var pages = new List<Guid>();
        for (var page = 1; page <= 3; page++)
        {
            var result = await ListAsync($"page={page}&pageSize=3");
            Assert.Equal(7, result.GetProperty("totalCount").GetInt32());
            Assert.Equal(page, result.GetProperty("page").GetInt32());
            Assert.Equal(3, result.GetProperty("pageSize").GetInt32());
            pages.AddRange(Ids(result));
        }

        Assert.Equal(created.Select(c => c.UserId).Reverse(), pages);
        Assert.Empty(Ids(await ListAsync("page=4&pageSize=3")));

        // A page size above the cap is clamped, not refused.
        Assert.Equal(100, (await ListAsync("pageSize=1000")).GetProperty("pageSize").GetInt32());

        // A value that is not a value is a 400, not an empty page.
        Assert.Equal(HttpStatusCode.BadRequest, (await platform.GetAsync("/api/admin/users?accountType=student")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await platform.GetAsync("/api/admin/users?role=teacher")).Status);
    }

    // ======================================================================= who may

    [SqlFact]
    public async Task OnlyAPlatformAdminReachesTheAdminUserEndpoints()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var learner = await App.SignInAsync(AppRoles.Child, "Child", age: 10);

        var candidate = await App.SignInAsync(AppRoles.Parent, email: $"{Guid.NewGuid():N}@uni.test");
        var universityAdmin = App.ClientFor(candidate.UserId, AppRoles.UniversityAdmin);
        var parent = await App.SignInAsync(AppRoles.Parent);

        foreach (var who in new[] { universityAdmin, parent, learner })
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await who.GetAsync("/api/admin/users")).Status);
            Assert.Equal(HttpStatusCode.Forbidden,
                (await who.GetAsync($"/api/admin/users/{learner.UserId}/account-type/history")).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await who.PutAsync($"/api/admin/users/{learner.UserId}/account-type",
                new { accountType = "UniversityStudent", reason = "trying" })).Status);
        }

        // Unchanged by any of it.
        var (_, me) = await learner.GetAsync("/api/users/me");
        Assert.Equal("Child", me.GetProperty("accountType").GetString());
        Assert.Empty(await HistoryAsync(platform, learner.UserId));

        Assert.Equal(HttpStatusCode.OK, (await platform.GetAsync("/api/admin/users")).Status);
    }
}
