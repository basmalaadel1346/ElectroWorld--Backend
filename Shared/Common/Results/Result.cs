namespace Shared.Common.Results;

public class Result
{
    public bool IsSuccess { get; }
    public string? Error { get; }

    /// <summary>
    /// Optional machine-readable reason for a failure ("NotFound", "Conflict",
    /// "Forbidden" …), so a controller can pick the status without parsing the Arabic
    /// message. Null for the many failures that are simply a bad request.
    /// </summary>
    public string? Code { get; }

    /// <summary>
    /// A more specific machine-readable reason than <see cref="Code"/>, for a failure the
    /// client can do something about — "HasLearners" on a delete means "offer archive
    /// instead". <see cref="Code"/> still decides the HTTP status; this is what the
    /// response's <c>code</c> field carries in its place. Null when the category says it all.
    /// </summary>
    public string? Reason { get; }

    protected Result(bool isSuccess, string? error, string? code = null, string? reason = null)
    {
        IsSuccess = isSuccess;
        Error = error;
        Code = code;
        Reason = reason;
    }

    public static Result Success() => new(true, null);
    public static Result Failure(string error) => new(false, error);
    public static Result Failure(string error, string? code) => new(false, error, code);
    public static Result Failure(string error, string? code, string? reason) => new(false, error, code, reason);
}

public class Result<T> : Result
{
    public T? Value { get; }

    protected Result(T? value, bool isSuccess, string? error, string? code = null, string? reason = null)
        : base(isSuccess, error, code, reason)
        => Value = value;

    public static Result<T> Success(T value) => new(value, true, null);
    public static new Result<T> Failure(string error) => new(default, false, error);
    public static new Result<T> Failure(string error, string? code) => new(default, false, error, code);
    public static new Result<T> Failure(string error, string? code, string? reason) => new(default, false, error, code, reason);
}

/// <summary>
/// The codes <see cref="Result.Code"/> uses, and the specific reasons
/// (<see cref="Result.Reason"/>) a client may act on. Controllers map the codes to
/// statuses; the response envelope's <c>code</c> field carries the reason when there is
/// one, otherwise the code (and <see cref="Validation"/> for a plain 400).
/// </summary>
public static class ResultCodes
{
    public const string NotFound = "NotFound";
    public const string Conflict = "Conflict";
    public const string Forbidden = "Forbidden";

    /// <summary>401: no token, or one that is expired or invalid.</summary>
    public const string Unauthorized = "Unauthorized";

    /// <summary>A plain 400: the request itself was wrong. What a failure with no code is reported as.</summary>
    public const string Validation = "Validation";

    /// <summary>413: the upload is bigger than Import:MaxUploadMegabytes.</summary>
    public const string TooLarge = "TooLarge";

    /// <summary>410: the thing existed but is over (an expired game session).</summary>
    public const string Gone = "Gone";

    /// <summary>500: our fault. The message is deliberately generic.</summary>
    public const string ServerError = "ServerError";

    // ---- Specific 409 reasons. Each names the alternative the client should offer.

    /// <summary>Learners have started it, so it cannot be deleted (or made a draft again): archive or hide it instead.</summary>
    public const string HasLearners = "HasLearners";

    /// <summary>It was published once, so it is never deleted: hide it instead.</summary>
    public const string Published = "Published";

    /// <summary>Other structure or content still belongs to it: archive it, or remove what is under it first.</summary>
    public const string InUse = "InUse";
}
