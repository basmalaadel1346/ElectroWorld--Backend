using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Shared.Common.Ai;
using Shared.Users;
using TutoringBL.Services;
using TutoringDA.Context;
using TutoringDA.Entities;
using UsersDA.Context;

namespace Integration.Tests;

/// <summary>
/// Pro mode (a learner's own AI key) and the AI-spend history, through the real API and
/// database: who may add a key, that it is stored encrypted and never returned, that the
/// AI routing finds it for the mapped task only — and that old daily spend rows roll up
/// into monthly ones without losing a call.
/// </summary>
[Collection(DatabaseCollection.Name)]
public sealed class AiKeysAndSpendTests : IDisposable
{
    private readonly VoltApp? _app;
    private readonly AcceptsKeysStartingWithGood _verifier = new();

    public AiKeysAndSpendTests(TestDatabase db)
    {
        if (!string.IsNullOrWhiteSpace(db.ConnectionString))
            _app = new VoltApp(db.ConnectionString, services: services =>
            {
                services.RemoveAll<IAiKeyVerifier>();
                services.AddSingleton<IAiKeyVerifier>(_verifier);
            });
    }

    public void Dispose() => _app?.Dispose();

    private VoltApp App => _app!;

    [SqlFact]
    public async Task AUniversityStudentAddsAKey_ItIsEncrypted_NeverReturned_AndRoutedForItsTaskOnly()
    {
        var student = await App.SignInAsync(AppRoles.Child, "UniversityStudent", age: 21);
        var child = await App.SignInAsync(AppRoles.Child, "Child", age: 10);
        const string key = "good-key-0123456789-abcdefXYZ";

        var (_, options) = await student.GetAsync("/api/users/me/ai-keys/options");
        Assert.True(options.GetProperty("allowed").GetBoolean());

        // A child account may not (Ai:UserKeys:AllowChildAccounts is off).
        Assert.False((await child.GetAsync("/api/users/me/ai-keys/options")).Data.GetProperty("allowed").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden,
            (await child.PostAsync("/api/users/me/ai-keys", new { provider = "Claude", apiKey = key, tasks = new[] { "hints" } })).Status);

        // A key the provider rejects is not saved.
        Assert.Equal(HttpStatusCode.BadRequest,
            (await student.PostAsync("/api/users/me/ai-keys", new { provider = "Claude", apiKey = "bad-key-0123456789-abcdef", tasks = new[] { "hints" } })).Status);

        var (status, added) = await student.PostAsync("/api/users/me/ai-keys",
            new { provider = "Claude", apiKey = key, tasks = new[] { "essay_grading" } });
        Assert.True(status == HttpStatusCode.OK, added.ToString());
        Assert.Equal("…fXYZ", added.GetProperty("keyHint").GetString());
        Assert.DoesNotContain(key, added.ToString());

        var keyId = added.GetProperty("id").GetInt64();

        using (var scope = App.Services.CreateScope())
        {
            // Stored encrypted: the column never holds the key.
            var stored = await scope.ServiceProvider.GetRequiredService<UsersDbContext>().UserAiKeys.SingleAsync(k => k.Id == keyId);
            Assert.DoesNotContain(key, stored.EncryptedKey);

            // The routing finds it for the mapped task — and not for another one.
            var store = scope.ServiceProvider.GetRequiredService<IUserAiKeyStore>();
            Assert.Equal(key, (await store.GetForTaskAsync(student.UserId, UserAiTasks.EssayGrading))!.ApiKey);
            Assert.Null(await store.GetForTaskAsync(student.UserId, UserAiTasks.Hints));
        }

        // Re-mapping and pausing.
        await student.OkAsync(HttpMethod.Patch, $"/api/users/me/ai-keys/{keyId}", new { tasks = new[] { "hints", "tutor" }, isActive = false });

        using (var scope = App.Services.CreateScope())
            Assert.Null(await scope.ServiceProvider.GetRequiredService<IUserAiKeyStore>().GetForTaskAsync(student.UserId, UserAiTasks.Hints));

        // Someone else's key is not theirs to touch; deleting returns the tasks to the free route.
        Assert.Equal(HttpStatusCode.NotFound, (await child.DeleteAsync($"/api/users/me/ai-keys/{keyId}")).Status);
        await student.OkAsync(HttpMethod.Delete, $"/api/users/me/ai-keys/{keyId}");
        Assert.Equal(0, (await student.GetAsync("/api/users/me/ai-keys")).Data.GetArrayLength());
    }

    [SqlFact]
    public async Task ARequestRefusedHereNeverReachesTheProvider_AndARefusedChangeSavesNothing()
    {
        var student = await App.SignInAsync(AppRoles.Child, "UniversityStudent", age: 22);

        for (var i = 0; i < 5; i++)
            await student.OkAsync(HttpMethod.Post, "/api/users/me/ai-keys",
                new { provider = "Gemini", apiKey = $"good-key-{i}-0123456789abcdef", tasks = new[] { "hints" } });

        var calls = _verifier.Calls;

        // A sixth key, an unknown task, a key too short: refused before any provider call.
        Assert.Equal(HttpStatusCode.Conflict, (await student.PostAsync("/api/users/me/ai-keys",
            new { provider = "Gemini", apiKey = "good-key-6-0123456789abcdef", tasks = new[] { "hints" } })).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await student.PostAsync("/api/users/me/ai-keys",
            new { provider = "Gemini", apiKey = "good-key-7-0123456789abcdef", tasks = new[] { "astrology" } })).Status);
        Assert.Equal(calls, _verifier.Calls);

        // A change with a bad task list is refused whole: the new key is not tested, not saved.
        var keyId = (await student.GetAsync("/api/users/me/ai-keys")).Data[0].GetProperty("id").GetInt64();
        var before = (await student.GetAsync("/api/users/me/ai-keys")).Data[0].GetProperty("keyHint").GetString();

        Assert.Equal(HttpStatusCode.BadRequest, (await student.PatchAsync($"/api/users/me/ai-keys/{keyId}",
            new { apiKey = "good-key-new-0123456789abcdWXYZ", tasks = new[] { "astrology" } })).Status);

        Assert.Equal(calls, _verifier.Calls);
        Assert.Equal(before, (await student.GetAsync("/api/users/me/ai-keys")).Data[0].GetProperty("keyHint").GetString());
    }

    [SqlFact]
    public async Task OldDailySpendRollsUpIntoMonths_AndTheMonthlyReportStillShowsIt()
    {
        var platform = await App.SignInAsync(AppRoles.Admin);
        var old = DateOnly.FromDateTime(DateTime.UtcNow).AddMonths(-9);
        var oldMonth = new DateOnly(old.Year, old.Month, 1);

        using (var scope = App.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TutoringDbContext>();

            db.AiSpend.AddRange(
                new AiSpend { SpendDate = oldMonth, Provider = "Gemini", Feature = "rollup-test", Model = "gemini-3.8-flash", Calls = 3, InputTokens = 100, UpdatedAt = DateTime.UtcNow },
                new AiSpend { SpendDate = oldMonth.AddDays(5), Provider = "Gemini", Feature = "rollup-test", Model = "gemini-3.8-flash", Calls = 4, InputTokens = 50, UpdatedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();

            var rolled = await scope.ServiceProvider.GetRequiredService<AiSpendStore>().RollUpOldDailyRowsAsync(CancellationToken.None);
            Assert.True(rolled >= 2);

            Assert.False(await db.AiSpend.AnyAsync(r => r.Feature == "rollup-test"));

            var month = await db.AiSpendMonthly.SingleAsync(r => r.Feature == "rollup-test");
            Assert.Equal((oldMonth, 7L, 150L), (month.SpendMonth, month.Calls, month.InputTokens));

            // Rolling up again adds nothing: the daily rows are gone.
            await scope.ServiceProvider.GetRequiredService<AiSpendStore>().RollUpOldDailyRowsAsync(CancellationToken.None);
            Assert.Equal(7L, (await db.AiSpendMonthly.SingleAsync(r => r.Feature == "rollup-test")).Calls);
        }

        var (_, report) = await platform.GetAsync($"/api/tutoring/admin/ai-spend/monthly?from={oldMonth:yyyy-MM-dd}&to={oldMonth:yyyy-MM-dd}");
        var row = report.GetProperty("rows").EnumerateArray().Single(r => r.GetProperty("feature").GetString() == "rollup-test");

        Assert.Equal(7, row.GetProperty("calls").GetInt64());
        Assert.Equal(0m, row.GetProperty("estimatedCostUsd").GetDecimal());   // the free model costs exactly $0
    }

    private sealed class AcceptsKeysStartingWithGood : IAiKeyVerifier
    {
        private int _calls;

        /// <summary>How many times a key was sent to the "provider".</summary>
        public int Calls => Volatile.Read(ref _calls);

        public Task<AiKeyCheck> VerifyAsync(string provider, string apiKey, string? model, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);

            return Task.FromResult(apiKey.StartsWith("good", StringComparison.Ordinal)
                ? new AiKeyCheck(true, model ?? "default-model", null)
                : new AiKeyCheck(false, model, "المفتاح اترفض من المزوّد", "rejected"));
        }
    }
}
