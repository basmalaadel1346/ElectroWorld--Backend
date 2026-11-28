namespace UsersDA.Entities;
public class AccountTypeChange
{
    public long Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>Null for a first choice — there was no type before it.</summary>
    public string? PreviousType { get; set; }

    /// <summary>Child | UniversityStudent.</summary>
    public string NewType { get; set; } = null!;

    /// <summary>SelfChoice | AdminOverride (CK_AccountTypeChanges_Source).</summary>
    public string Source { get; set; } = null!;

    /// <summary>The admin's reason. Required for an override, null for a self choice.</summary>
    public string? Reason { get; set; }

    /// <summary>The learner for a self choice, the admin for an override. No foreign key, on purpose.</summary>
    public Guid ChangedByUserId { get; set; }

    public DateTime ChangedAt { get; set; }
}
