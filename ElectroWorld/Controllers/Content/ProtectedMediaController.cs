using ContentBL.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Shared.Users;

namespace ElectroWorld.Controllers.Content;

/// <summary>
/// Serves uploaded images — the same <c>/uploads/...</c> URLs lessons and questions have
/// always stored — but only with a valid access token.
///
/// They used to be static files under wwwroot: anyone with the URL could fetch them, no
/// token needed. The approved rule is that books and images are not served from a public
/// path without a token. Clients send the token as they do for every other call; in
/// Flutter, <c>Image.network(url, headers: {'Authorization': 'Bearer …'})</c>.
///
/// Original uploads (the PDFs and ZIPs an import is made from) are NOT under
/// <c>/uploads</c> and are never served here: a student sees the extracted lessons, never
/// the book itself.
///
/// An image a lesson shows is served only to whoever may open that lesson
/// (<see cref="LessonMediaAccess"/>): a draft's image is not a way round the draft rule.
/// </summary>
[ApiController]
[Route("uploads")]
[Authorize]
public class ProtectedMediaController : ControllerBase
{
    private readonly MediaStorage _storage;
    private readonly LessonMediaAccess _access;

    public ProtectedMediaController(MediaStorage storage, LessonMediaAccess access)
    {
        _storage = storage;
        _access = access;
    }

    /// <summary>An uploaded image. 401 without a token; 404 for anything that is not a file of ours.</summary>
    /// <remarks>
    /// A lesson image (one a lesson's content block shows) is served only to someone who may
    /// open that lesson — a learner who can see it, or an admin responsible for it — and is a
    /// 404 for anyone else, exactly like a missing file. Other images (question and option
    /// images) are served to any signed-in user.
    /// </remarks>
    [HttpGet("{**path}")]
    [Produces("image/png", "image/jpeg", "image/webp")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Get(string path, CancellationToken ct)
    {
        var fullPath = _storage.PathForUrl($"/uploads/{path}");

        if (fullPath is null || !System.IO.File.Exists(fullPath))
            return NotFound();

        // Decided on the canonical URL of the file actually found, never on the request's own
        // spelling of it — "./" or "//" must not slip a draft's image past the lesson check.
        var actor = ContentActor.From(User, User.GetUserId());

        if (!await _access.CanReadAsync(_storage.UrlForPath(fullPath), actor, ct))
            return NotFound();

        // Private: a shared cache must never hand one user's authorised response to the
        // next caller, who may have no token at all.
        Response.Headers.CacheControl = "private, max-age=3600";

        return PhysicalFile(fullPath, MediaStorage.ContentTypeFor(fullPath), enableRangeProcessing: true);
    }
}
