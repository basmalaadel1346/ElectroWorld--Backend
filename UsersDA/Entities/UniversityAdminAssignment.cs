namespace UsersDA.Entities;

/// <summary>
/// A University admin and the university they manage. Only a Platform admin creates
/// one. The university lives in the Content module, so UniversityId is a plain column
/// with no foreign key — the cross-module convention.
/// </summary>
public class UniversityAdminAssignment
{
    public Guid UserId { get; set; }

    public int UniversityId { get; set; }

    public DateTime AssignedAt { get; set; }

    public Guid? AssignedByUserId { get; set; }

    public virtual User User { get; set; } = null!;
}
