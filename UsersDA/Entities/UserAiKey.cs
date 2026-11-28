using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace UsersDA.Entities;

/// <summary>A learner's own AI API key (Pro mode), encrypted at rest via ASP.NET Data Protection.</summary>
[Table("UserAiKeys", Schema = "Users")]
[Index(nameof(UserId), Name = "IX_UserAiKeys_UserId")]
public class UserAiKey
{
    [Key]
    public long Id { get; set; }

    public Guid UserId { get; set; }

    /// <summary>Claude | OpenAI | Gemini.</summary>
    [MaxLength(20)]
    public string Provider { get; set; } = null!;

    /// <summary>The Data Protection payload. Unreadable without the application's key ring.</summary>
    public string EncryptedKey { get; set; } = null!;

    /// <summary>"…" and the last four characters — enough to tell keys apart, useless to anyone else.</summary>
    [MaxLength(12)]
    public string KeyHint { get; set; } = null!;

    /// <summary>The learner's chosen model, or null for the configured default.</summary>
    [MaxLength(100)]
    public string? Model { get; set; }

    public bool IsActive { get; set; } = true;

    [Precision(3)]
    public DateTime CreatedAt { get; set; }

    [Precision(3)]
    public DateTime UpdatedAt { get; set; }

    [Precision(3)]
    public DateTime? LastUsedAt { get; set; }

    [Precision(3)]
    public DateTime? LastErrorAt { get; set; }

    /// <summary>rejected | rate_limited | timeout | unusable_reply | failed — never the provider's own message.</summary>
    [MaxLength(40)]
    public string? LastError { get; set; }

    public virtual ICollection<UserAiTaskRoute> Routes { get; set; } = new List<UserAiTaskRoute>();
}

/// <summary>Which of the learner's keys answers a task. One key per task.</summary>
[Table("UserAiTaskRoutes", Schema = "Users")]
[PrimaryKey(nameof(UserId), nameof(Task))]
[Index(nameof(KeyId), Name = "IX_UserAiTaskRoutes_KeyId")]
public class UserAiTaskRoute
{
    public Guid UserId { get; set; }

    /// <summary>hints | essay_grading | tutor.</summary>
    [MaxLength(30)]
    public string Task { get; set; } = null!;

    public long KeyId { get; set; }

    [ForeignKey(nameof(KeyId))]
    [DeleteBehavior(DeleteBehavior.Cascade)]
    public virtual UserAiKey Key { get; set; } = null!;
}
