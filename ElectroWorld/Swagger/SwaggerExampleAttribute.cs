namespace ElectroWorld.Swagger;

/// <summary>
/// Specifies a realistic JSON example for a given HTTP status code in Swagger,
/// matching the exact messages returned at runtime.
/// Used for documentation purposes only and has no effect on actual API responses.
/// </summary>
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public class SwaggerExampleAttribute : Attribute
{
    public int StatusCode { get; }
    public string Json { get; }

    public SwaggerExampleAttribute(int statusCode, string json)
    {
        StatusCode = statusCode;
        Json = json;
    }
}
