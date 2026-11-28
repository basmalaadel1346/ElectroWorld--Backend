using AIIntegration;
using ElectroWorld.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Shared.Common.Ai;
using Shared.Common.Api;
using Shared.Common.Results;
using Shared.Users;
using UsersBL.DTOs;
using UsersBL.Services;

namespace ElectroWorld.Controllers.Users;

/// <summary>
/// Pro mode: a learner's own AI keys. A university student may add a Claude, OpenAI or
/// Gemini key and map it to tasks — `hints`, `essay_grading`, `tutor`. Those tasks then
/// try the learner's key first (at their own expense) and fall back to the platform's
/// free route when it fails. Without a key nothing changes: the free route answers.
///
/// The key is checked with one tiny call before it is saved, stored encrypted, and never
/// returned — responses show `keyHint` ("…a1b2") only.
/// </summary>
[ApiController]
[Route("api/users/me/ai-keys")]
[Authorize]
[ProducesResponseType(StatusCodes.Status401Unauthorized)]
public class UserAiKeysController : ControllerBase
{
    private readonly UserAiKeyService _keys;
    private readonly IAiKeyVerifier _verifier;
    private readonly AiSettings _ai;

    public UserAiKeysController(UserAiKeyService keys, IAiKeyVerifier verifier, IOptions<AiSettings> ai)
    {
        _keys = keys;
        _verifier = verifier;
        _ai = ai.Value;
    }

    private Guid UserId => User.GetUserId();

    /// <summary>What the Pro-mode screen can offer this learner.</summary>
    [HttpGet("options")]
    [ProducesResponseType(typeof(ApiResponse<UserAiKeyOptionsResponse>), StatusCodes.Status200OK)]
    public async Task<IActionResult> Options(CancellationToken ct)
    {
        var allowed = _ai.UserKeys.Enabled && await _keys.IsAllowedAsync(UserId, _ai.UserKeys.AllowChildAccounts, ct);

        return Ok(ApiResponse<UserAiKeyOptionsResponse>.Ok(new UserAiKeyOptionsResponse(
            allowed,
            [.. UserAiKeyProviders.All],
            [.. UserAiTasks.All],
            new Dictionary<string, string?>
            {
                [UserAiKeyProviders.Claude] = _ai.UserKeys.ClaudeModel,
                [UserAiKeyProviders.OpenAI] = string.IsNullOrWhiteSpace(_ai.UserKeys.OpenAiModel) ? null : _ai.UserKeys.OpenAiModel,
                [UserAiKeyProviders.Gemini] = string.IsNullOrWhiteSpace(_ai.UserKeys.GeminiModel) ? _ai.Gemini.ResolveModel() : _ai.UserKeys.GeminiModel
            },
            UserAiKeyService.MaxKeysPerUser)));
    }

    /// <summary>The learner's keys (never the keys themselves).</summary>
    [HttpGet]
    [ProducesResponseType(typeof(ApiResponse<List<UserAiKeyResponse>>), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(ApiResponse<List<UserAiKeyResponse>>.Ok(await _keys.ListAsync(UserId, ct)));

    /// <summary>Add a key. It is tested with one tiny call first; a key the provider rejects is not saved.</summary>
    [HttpPost]
    [ProducesResponseType(typeof(ApiResponse<UserAiKeyResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<UserAiKeyResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(ApiResponse<UserAiKeyResponse>), StatusCodes.Status403Forbidden)]
    public async Task<IActionResult> Add([FromBody] CreateUserAiKeyRequest request, CancellationToken ct)
    {
        if (!_ai.UserKeys.Enabled)
            return this.Failure<UserAiKeyResponse>(Result.Failure("مفاتيح الـ AI الخاصة مقفولة حالياً", ResultCodes.Forbidden));

        // Every local check first: a request refused anyway never reaches the provider.
        if (await _keys.CheckCanAddAsync(UserId, request, _ai.UserKeys.AllowChildAccounts, ct) is { IsSuccess: false } refused)
            return this.Failure<UserAiKeyResponse>(refused);

        var check = await _verifier.VerifyAsync(request.Provider ?? string.Empty, request.ApiKey ?? string.Empty, request.Model, ct);

        if (!check.Ok)
            return this.Failure<UserAiKeyResponse>(Result.Failure(check.Error ?? "المفتاح مش شغال"));

        return this.From(await _keys.AddAsync(UserId, request, _ai.UserKeys.AllowChildAccounts, ct), "تم حفظ المفتاح");
    }

    /// <summary>Change a key's tasks or model, pause it, or rotate it (a new key is tested before it is saved).</summary>
    [HttpPatch("{id:long}")]
    [ProducesResponseType(typeof(ApiResponse<UserAiKeyResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<UserAiKeyResponse>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Update(long id, [FromBody] UpdateUserAiKeyRequest request, CancellationToken ct)
    {
        if (await _keys.CheckCanUpdateAsync(UserId, id, request, ct) is { IsSuccess: false } refused)
            return this.Failure<UserAiKeyResponse>(refused);

        if (request.ApiKey is not null)
        {
            var current = await _keys.RevealForTestAsync(UserId, id, ct);
            if (current is null)
                return this.Failure<UserAiKeyResponse>(Result.Failure("المفتاح غير موجود", ResultCodes.NotFound));

            var check = await _verifier.VerifyAsync(current.Value.Provider, request.ApiKey, request.Model ?? current.Value.Model, ct);
            if (!check.Ok)
                return this.Failure<UserAiKeyResponse>(Result.Failure(check.Error ?? "المفتاح مش شغال"));
        }

        return this.From(await _keys.UpdateAsync(UserId, id, request, ct), "تم التعديل");
    }

    /// <summary>Delete a key. Its tasks go back to the platform's free route.</summary>
    [HttpDelete("{id:long}")]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(long id, CancellationToken ct) =>
        this.From(await _keys.DeleteAsync(UserId, id, ct), "تم حذف المفتاح");

    /// <summary>Test a saved key now (one tiny call).</summary>
    [HttpPost("{id:long}/test")]
    [ProducesResponseType(typeof(ApiResponse<AiKeyCheck>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AiKeyCheck>), StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Test(long id, CancellationToken ct)
    {
        var key = await _keys.RevealForTestAsync(UserId, id, ct);
        if (key is null)
            return this.Failure<AiKeyCheck>(Result.Failure("المفتاح غير موجود", ResultCodes.NotFound));

        var check = await _verifier.VerifyAsync(key.Value.Provider, key.Value.ApiKey, key.Value.Model, ct);
        await _keys.RecordOutcomeAsync(id, check.Ok, check.Ok ? null : check.Outcome ?? "failed", ct);

        return Ok(ApiResponse<AiKeyCheck>.Ok(check, check.Ok ? "المفتاح شغال" : "المفتاح مش شغال"));
    }
}
