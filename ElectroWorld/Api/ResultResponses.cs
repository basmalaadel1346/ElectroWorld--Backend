using Microsoft.AspNetCore.Mvc;
using Shared.Common.Api;
using Shared.Common.Results;

namespace ElectroWorld.Api;

/// <summary>
/// Turns a failed <see cref="Result"/> into the right status, from its
/// <see cref="Result.Code"/>: NotFound → 404, Conflict → 409, Forbidden → 403, anything
/// else → 400. One mapping, so "another university's chapter" is a 404 on every endpoint
/// rather than whatever each controller happened to pick.
///
/// The envelope also carries a machine-readable <c>code</c>: the result's specific
/// <see cref="Result.Reason"/> when it has one ("HasLearners", "Published", "InUse"),
/// otherwise its category, and <see cref="ResultCodes.Validation"/> for a plain 400. The
/// dashboard reads it to offer "archive" or "hide" on a refused delete instead of parsing
/// the Arabic message. It is an added field, so a client that never reads it is unaffected.
/// </summary>
public static class ResultResponses
{
    public static IActionResult Failure<T>(this ControllerBase controller, Result result)
    {
        var body = ApiResponse<T>.Fail(result.Error ?? "تعذّر تنفيذ الطلب", CodeOf(result));
        return Status(controller, result.Code, body);
    }

    public static IActionResult Failure(this ControllerBase controller, Result result)
    {
        var body = ApiResponse.Fail(result.Error ?? "تعذّر تنفيذ الطلب", CodeOf(result));
        return Status(controller, result.Code, body);
    }

    /// <summary>What the envelope's <c>code</c> says: the specific reason, else the category, else Validation.</summary>
    public static string CodeOf(Result result) => result.Reason ?? result.Code ?? ResultCodes.Validation;

    public static IActionResult From<T>(this ControllerBase controller, Result<T> result, string? message = null) =>
        result.IsSuccess
            ? controller.Ok(message is null ? ApiResponse<T>.Ok(result.Value!) : ApiResponse<T>.Ok(result.Value!, message))
            : controller.Failure<T>(result);

    public static IActionResult From(this ControllerBase controller, Result result, string message) =>
        result.IsSuccess ? controller.Ok(ApiResponse.Ok(message)) : controller.Failure(result);

    private static IActionResult Status(ControllerBase controller, string? code, object body) => code switch
    {
        ResultCodes.NotFound => controller.NotFound(body),
        ResultCodes.Conflict => controller.Conflict(body),
        ResultCodes.Forbidden => controller.StatusCode(StatusCodes.Status403Forbidden, body),
        _ => controller.BadRequest(body)
    };
}
