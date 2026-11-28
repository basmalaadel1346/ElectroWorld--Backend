namespace Shared.Content;

/// <summary>
/// A lesson's teaching material, for a module that needs to explain it rather
/// than render it — above all the tutoring AI, whose answers are only as good as
/// the lesson text it was given.
///
/// This is the one place admin-authored lesson content leaves the Content module,
/// so it is worth being explicit about what it is: TRUSTED text. It was written by
/// an admin, not by a child, which is why it may be put in a prompt as material
/// while a child's question is handled as untrusted input.
/// </summary>
public interface ILessonMaterial
{
    /// <summary>
    /// The lesson and its content blocks in order, or null when the lesson does not
    /// exist or this learner may not see it (unpublished, or in an archived chapter they
    /// never started). Such a lesson is reported as missing: the child cannot be studying
    /// it, so nothing should be explaining it either.
    /// </summary>
    Task<LessonMaterial?> GetAsync(int lessonId, Guid learnerId, CancellationToken cancellationToken = default);
}

/// <param name="LessonId">The lesson.</param>
/// <param name="LevelId">The level it belongs to.</param>
/// <param name="Title">Its title.</param>
/// <param name="Description">Its description, when it has one.</param>
/// <param name="Blocks">Its content blocks, in the order a child reads them.</param>
public sealed record LessonMaterial(
    int LessonId,
    int LevelId,
    string Title,
    string? Description,
    IReadOnlyList<LessonMaterialBlock> Blocks);

/// <param name="Id">The block's id.</param>
/// <param name="ContentTypeName">"Text", "Image", … — what kind of block it is.</param>
/// <param name="Text">
/// Its text. Null for a block that is only media: an image carries nothing a
/// text-only model can read, so it is left out rather than sent as an empty block.
/// </param>
public sealed record LessonMaterialBlock(int Id, string ContentTypeName, string? Text);
