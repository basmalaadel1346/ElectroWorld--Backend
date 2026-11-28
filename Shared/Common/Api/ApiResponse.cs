using System.Text.Json.Serialization;

namespace Shared.Common.Api;
// Standardized envelope for all API responses across the solution so clients
// can parse a consistent structure regardless of the endpoint called.
public class ApiResponse<T>
{
    public bool Success { get; set; }
    public string Message { get; set; } = default!;
    public T? Data { get; set; }

    /// <summary>
    /// A failure's machine-readable code ("NotFound", "Conflict", "Validation", or a specific
    /// reason such as "HasLearners"), so a client can decide what to offer without parsing the
    /// Arabic <see cref="Message"/>. Additive: absent on every success, and on the failures
    /// that predate it — clients that ignore it see exactly the old envelope. Ignored when
    /// null whatever the serializer's settings, because the exception middleware serializes
    /// with plain Web defaults.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; set; }

    public static ApiResponse<T> Ok(T data, string message = "تمت العملية بنجاح") =>
        new() { Success = true, Message = message, Data = data };

    [Obsolete("Every failure carries a machine-readable code: use Fail(message, ResultCodes.X).", error: true)]
    public static ApiResponse<T> Fail(string message) =>
        new() { Success = false, Message = message, Data = default };

    public static ApiResponse<T> Fail(string message, string? code) =>
        new() { Success = false, Message = message, Data = default, Code = code };
}

// Data-free variant for endpoints that return no payload (e.g., Logout).
public class ApiResponse
{
    public bool Success { get; set; }
    public string Message { get; set; } = default!;

    /// <summary>See <see cref="ApiResponse{T}.Code"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Code { get; set; }

    public static ApiResponse Ok(string message = "تمت العملية بنجاح") =>
        new() { Success = true, Message = message };

    [Obsolete("Every failure carries a machine-readable code: use Fail(message, ResultCodes.X).", error: true)]
    public static ApiResponse Fail(string message) =>
        new() { Success = false, Message = message };

    public static ApiResponse Fail(string message, string? code) =>
        new() { Success = false, Message = message, Code = code };
}
