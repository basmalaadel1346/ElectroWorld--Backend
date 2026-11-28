using System.IdentityModel.Tokens.Jwt;
using Shared.Common.Ai;

namespace ElectroWorld.Middleware;

/// <summary>
/// Tells the AI routing who the current request is for (<see cref="AiCaller"/>), so a
/// university student is never routed to the FastAPI service and a learner's own API key
/// (Pro mode) is tried first — without every AI request contract carrying the user id.
/// Runs after authentication; an anonymous request simply has no caller.
/// </summary>
public sealed class AiCallerMiddleware
{
    private readonly RequestDelegate _next;

    public AiCallerMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var sub = context.User.Identity?.IsAuthenticated == true
            ? context.User.FindFirst(JwtRegisteredClaimNames.Sub)?.Value
            : null;

        if (!Guid.TryParse(sub, out var userId))
        {
            await _next(context);
            return;
        }

        using (AiCaller.Begin(userId))
            await _next(context);
    }
}
