namespace Shared.Common.Exceptions;

/// <summary>
/// Thrown when the caller is signed in with a role that may use the endpoint, but the
/// thing they asked for is reserved for a higher role — for example a University admin
/// creating a placement test, which only the Platform admin may author. Maps to HTTP 403
/// in ExceptionMiddleware.
///
/// Never use it for "another university's row": that is reported as
/// KeyNotFoundException (404), so the answer does not confirm the id exists.
/// </summary>
public class ForbiddenException : Exception
{
    public ForbiddenException(string message) : base(message)
    {
    }

    public ForbiddenException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
