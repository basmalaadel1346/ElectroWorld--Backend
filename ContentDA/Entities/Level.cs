using System;
using System.Collections.Generic;

namespace ContentDA.Entities;

public partial class Level
{
    public int Id { get; set; }

    public string Title { get; set; } = null!;

    public string? Description { get; set; }

    public int Order { get; set; }

    /// <summary>
    /// The curriculum this level belongs to. Nullable for one reason only: every
    /// level that existed before tracks was assigned to the seeded "kids" track by
    /// migration 006, and a NULL here would mean a level nobody can reach. Treat it
    /// as required in new code.
    /// </summary>
    public int? TrackId { get; set; }

    /// <summary>
    /// A chapter students have started is archived, never deleted: it disappears from
    /// the map for anyone who has not started it, and stays for everyone who has.
    /// </summary>
    public bool IsArchived { get; set; }

    public DateTime? ArchivedAt { get; set; }

    public virtual Track? Track { get; set; }

    public virtual ICollection<Lesson> Lessons { get; set; } = new List<Lesson>();

    /// <summary>
    /// Learners who are done with this level as a chapter. Only ever populated on a
    /// track with <see cref="Track.UsesChapters"/>; see <see cref="ChapterCompletion"/>.
    /// </summary>
    public virtual ICollection<ChapterCompletion> ChapterCompletions { get; set; } = new List<ChapterCompletion>();
}
