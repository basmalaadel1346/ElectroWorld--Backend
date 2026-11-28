namespace Shared.Tutoring;

/// <summary>
/// The AI service could not be talked to, or answered something unusable: a
/// network failure, a 5xx, a 422 (which means WE sent something invalid), or a
/// body that did not parse.
///
/// It is deliberately NOT how a refusal or a model failure is reported — those
/// arrive as HTTP 200 with <c>fallback_required = true</c> and are ordinary
/// results. This exception means the integration itself is in trouble, and every
/// caller in TutoringBL catches it and degrades to a fallback the child can read.
///
/// Its message names the endpoint and the status for our logs. It is never shown
/// to a client: doing so would leak the service's URL and shape.
/// </summary>
public sealed class AiTutorServiceException : Exception
{
    public AiTutorServiceException(string message) : base(message)
    {
    }

    public AiTutorServiceException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
