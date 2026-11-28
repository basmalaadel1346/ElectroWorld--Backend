using System;
using System.Collections.Generic;

namespace UsersDA.Entities;

public partial class User
{
    public Guid Id { get; set; }

    public string? Email { get; set; }

    public string? PasswordHash { get; set; }

    public string FullName { get; set; } = null!;

    public string Role { get; set; } = null!;

    public string AuthProvider { get; set; } = null!;

    public string? ProviderUserId { get; set; }

    public int? Age { get; set; }

    public bool IsActive { get; set; }

    public DateTime? ConvertedFromGuestAt { get; set; }

    public DateTime CreatedAt { get; set; }

    /// <summary>
    /// Child | UniversityStudent — chosen ONCE at first login, saved, and used on every
    /// later login. Null until chosen: existing users choose at their first login after
    ///  Only Support or a Platform admin changes it afterwards.
    /// </summary>
    public string? AccountType { get; set; }

    public DateTime? AccountTypeChosenAt { get; set; }

    /// <summary>Who set it: the learner themselves, or the admin who changed it.</summary>
    public Guid? AccountTypeSetByUserId { get; set; }

    /// <summary>The universities this user administers, when their role is UniversityAdmin.</summary>
    public virtual ICollection<UniversityAdminAssignment> UniversityAdminAssignments { get; set; } =
        new List<UniversityAdminAssignment>();

    public virtual ICollection<ParentChildLink> ParentChildLinkChildUsers { get; set; } = new List<ParentChildLink>();

    public virtual ICollection<ParentChildLink> ParentChildLinkParentUsers { get; set; } = new List<ParentChildLink>();

    public virtual ICollection<PasswordResetOtp> PasswordResetOtps { get; set; } = new List<PasswordResetOtp>();

    public virtual ICollection<RefreshToken> RefreshTokens { get; set; } = new List<RefreshToken>();
}
