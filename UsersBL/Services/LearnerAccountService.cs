using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Shared.Content;
using Shared.Users;
using UsersDA.Context;

namespace UsersBL.Services;

/// <summary>
/// The account type: chosen once by the learner, changed afterwards only by a
/// Platform admin (on Support's request).
///
/// "Once" is enforced here and not in the app: a second choice that differs from the
/// first is refused, whoever asks and however. The approved decision is that a child
/// cannot switch themselves into the university track (or the reverse) — the two are
/// different products with different safety rules.
///
/// The choice is written through <see cref="AccountTypeWriter"/>, which records it in
/// the account's history (Users.AccountTypeChanges) in the same transaction.
/// </summary>
public sealed class LearnerAccountService : ILearnerAccount
{
    private readonly UsersDbContext _db;
    private readonly AccountTypeWriter _writer;
    private readonly UsersSettings _settings;

    public LearnerAccountService(UsersDbContext db, AccountTypeWriter writer, IOptions<UsersSettings> settings)
    {
        _db = db;
        _writer = writer;
        _settings = settings.Value;
    }

    public async Task<string?> GetAccountTypeAsync(Guid userId, CancellationToken cancellationToken = default) =>
        await _db.Users.AsNoTracking()
            .Where(u => u.Id == userId)
            .Select(u => u.AccountType)
            .FirstOrDefaultAsync(cancellationToken);

    public Task<bool> IsLearnerAsync(Guid userId, CancellationToken cancellationToken = default) =>
        _db.Users.AsNoTracking().AnyAsync(u => u.Id == userId && u.Role == AppRoles.Child, cancellationToken);

    public async Task<AccountTypeChoice> ChooseAsync(
        Guid userId, string accountType, CancellationToken cancellationToken = default)
    {
        var requested = LearnerTypeNames.Normalize(accountType);

        if (requested is null)
            return new AccountTypeChoice(null, AccountTypeOutcomes.Invalid,
                $"نوع الحساب غير صالح ({string.Join(" | ", LearnerTypeNames.All)})");

        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);

        if (user is null)
            return new AccountTypeChoice(null, AccountTypeOutcomes.NotFound, "المستخدم غير موجود");

        // Parents and admins are not learners; the choice does not apply to them.
        if (user.Role != AppRoles.Child)
            return new AccountTypeChoice(user.AccountType, AccountTypeOutcomes.NotALearner,
                "نوع الحساب بيتحدد لحسابات المتعلمين بس");

        if (user.AccountType == requested)
            return new AccountTypeChoice(requested, AccountTypeOutcomes.AlreadyThis);

        if (user.AccountType is not null)
            return new AccountTypeChoice(user.AccountType, AccountTypeOutcomes.AlreadyOther,
                "نوع الحساب اتحدد قبل كده ومينفعش يتغير من التطبيق. تواصل مع الدعم لو محتاج تغييره.");

        if (!_settings.AgeFits(user.Age, requested))
            return new AccountTypeChoice(null, AccountTypeOutcomes.AgeNotAllowed, _settings.AgeMessage(requested));

        // Conditional on the column still being empty (WHERE AccountType IS NULL): two
        // first-login requests can race (two taps, two devices), and the row has no
        // concurrency token to catch it. Only one of them changes the row — and writes the
        // history row with it; the other sees 0 rows and reports what was saved.
        var chosen = await _writer.TryWriteAsync(new AccountTypeWrite(
            userId, Expected: null, requested, AccountTypeChangeSources.SelfChoice, Reason: null, ChangedBy: userId),
            cancellationToken);

        if (!chosen)
        {
            var saved = await GetAccountTypeAsync(userId, cancellationToken);

            return saved == requested
                ? new AccountTypeChoice(saved, AccountTypeOutcomes.AlreadyThis)
                : new AccountTypeChoice(saved, AccountTypeOutcomes.AlreadyOther,
                    "نوع الحساب اتحدد قبل كده ومينفعش يتغير من التطبيق.");
        }

        // A first choice can still leave a current enrolment of the other type behind:
        // every pre-010 learner with progress was put on the kids ladder by 006, and one
        // who now chooses University Student must be asked for a track, not sent there.
        await _writer.MoveEnrolmentsAsync(userId, requested);

        return new AccountTypeChoice(requested, AccountTypeOutcomes.Chosen);
    }
}
