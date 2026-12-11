using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Shared.Common.Api;
using Shared.Common.Results;
using Shared.Users;
using UsersBL.DTOs;
using UsersBL.Interfaces;

namespace ElectroWorld.Controllers.Users;

[ApiController]
[Route("api/auth")]
public class AuthController : ControllerBase
{
    private readonly IAuthService _authService;
    private readonly IUserService _userService;

    public AuthController(IAuthService authService, IUserService userService)
    {
        _authService = authService;
        _userService = userService;
    }

    // RegisterGuestAsync currently has no failure path (always succeeds), so 400 Bad Request
    // is intentionally omitted to avoid documenting an unreachable response.
    [HttpPost("guest")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-register")]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"تم إنشاء حساب Guest بنجاح","data":{"userId":"3fa85f64-5717-4562-b3fc-2c963f66afa6","fullName":"Ahmed","role":"Child","authProvider":"Guest","accessToken":"eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...","refreshToken":"cXVpY2tSZWZyZXNoVG9rZW5WYWx1ZUV4YW1wbGU=","accessTokenExpiresAt":"2026-09-10T12:15:00Z","accountTypeRequired":true}}""")]
    public async Task<IActionResult> RegisterGuest([FromBody] RegisterGuestRequest request, CancellationToken ct)
    {
        var result = await _authService.RegisterGuestAsync(request, ct);
        return result.IsSuccess
            ? Ok(ApiResponse<AuthResponse>.Ok(result.Value!, "تم إنشاء حساب Guest بنجاح"))
            : BadRequest(ApiResponse<AuthResponse>.Fail(result.Error!, ResultCodes.Validation));
    }

    [HttpPost("register")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-register")]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status400BadRequest)]
    [SwaggerExample(200, """{"success":true,"message":"تم التسجيل بنجاح","data":{"userId":"3fa85f64-5717-4562-b3fc-2c963f66afa6","fullName":"Ahmed Ali","role":"Parent","authProvider":"Email","age":35,"accessToken":"eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...","refreshToken":"cXVpY2tSZWZyZXNoVG9rZW5WYWx1ZUV4YW1wbGU=","accessTokenExpiresAt":"2026-09-10T12:15:00Z","accountTypeRequired":false}}""")]
    [SwaggerExample(400, """{"success":false,"message":"البريد الإلكتروني مستخدم بالفعل","code":"Validation"}""")]
    public async Task<IActionResult> Register([FromBody] RegisterEmailRequest request, CancellationToken ct)
    {
        var result = await _authService.RegisterWithEmailAsync(request, ct);
        return result.IsSuccess
            ? Ok(ApiResponse<AuthResponse>.Ok(result.Value!, "تم التسجيل بنجاح"))
            : BadRequest(ApiResponse<AuthResponse>.Fail(result.Error!, ResultCodes.Validation));
    }

    [HttpPost("login")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-login")]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, """{"success":true,"message":"تم تسجيل الدخول بنجاح","data":{"userId":"3fa85f64-5717-4562-b3fc-2c963f66afa6","fullName":"Ahmed Ali","role":"Parent","authProvider":"Email","age":35,"accessToken":"eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...","refreshToken":"cXVpY2tSZWZyZXNoVG9rZW5WYWx1ZUV4YW1wbGU=","accessTokenExpiresAt":"2026-09-10T12:15:00Z","accountTypeRequired":false}}""")]
    [SwaggerExample(401, """{"success":false,"message":"بيانات الدخول غير صحيحة","code":"Unauthorized"}""")]
    public async Task<IActionResult> Login([FromBody] LoginEmailRequest request, CancellationToken ct)
    {
        var result = await _authService.LoginWithEmailAsync(request, ct);
        return result.IsSuccess
            ? Ok(ApiResponse<AuthResponse>.Ok(result.Value!, "تم تسجيل الدخول بنجاح"))
            : Unauthorized(ApiResponse<AuthResponse>.Fail(result.Error!, ResultCodes.Unauthorized));
    }

    [HttpPost("google")]
    [AllowAnonymous]
    [EnableRateLimiting("auth-register")]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status400BadRequest)]
    [SwaggerExample(200, """{"success":true,"message":"تم الدخول عن طريق Google بنجاح","data":{"userId":"3fa85f64-5717-4562-b3fc-2c963f66afa6","fullName":"Ahmed Ali","role":"Parent","authProvider":"Google","accessToken":"eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...","refreshToken":"cXVpY2tSZWZyZXNoVG9rZW5WYWx1ZUV4YW1wbGU=","accessTokenExpiresAt":"2026-09-10T12:15:00Z","accountTypeRequired":false}}""")]
    [SwaggerExample(400, """{"success":false,"message":"Google Token غير صالح","code":"Validation"}""")]
    public async Task<IActionResult> GoogleAuth([FromBody] GoogleAuthRequest request, CancellationToken ct)
    {
        var result = await _authService.LoginOrRegisterWithGoogleAsync(request, ct);
        return result.IsSuccess
            ? Ok(ApiResponse<AuthResponse>.Ok(result.Value!, "تم الدخول عن طريق Google بنجاح"))
            : BadRequest(ApiResponse<AuthResponse>.Fail(result.Error!, ResultCodes.Validation));
    }

    [HttpPost("refresh")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<AuthResponse>), StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, """{"success":true,"message":"تم تجديد التوكن بنجاح","data":{"userId":"3fa85f64-5717-4562-b3fc-2c963f66afa6","fullName":"Ahmed Ali","role":"Parent","authProvider":"Email","age":35,"accessToken":"eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9...","refreshToken":"cXVpY2tSZWZyZXNoVG9rZW5WYWx1ZUV4YW1wbGU=","accessTokenExpiresAt":"2026-09-10T12:15:00Z","accountTypeRequired":false}}""")]
    [SwaggerExample(401, """{"success":false,"message":"Refresh Token غير صالح أو منتهي","code":"Unauthorized"}""")]
    public async Task<IActionResult> Refresh([FromBody] RefreshTokenRequest request, CancellationToken ct)
    {
        var result = await _authService.RefreshTokenAsync(request, ct);
        return result.IsSuccess
            ? Ok(ApiResponse<AuthResponse>.Ok(result.Value!, "تم تجديد التوكن بنجاح"))
            : Unauthorized(ApiResponse<AuthResponse>.Fail(result.Error!, ResultCodes.Unauthorized));
    }

    // 401 here applies to a missing, invalid, or expired Access Token in the Authorization header;
    // handled by JwtBearerEvents.OnChallenge before reaching the action (envelope added by Swagger filter).
    [HttpPost("logout")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, """{"success":true,"message":"تم تسجيل الخروج بنجاح"}""")]
    [SwaggerExample(400, """{"success":false,"message":"Token غير موجود","code":"Validation"}""")]
    public async Task<IActionResult> Logout([FromBody] RefreshTokenRequest request, CancellationToken ct)
    {
        var result = await _authService.LogoutAsync(request, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Ok("تم تسجيل الخروج بنجاح"))
            : BadRequest(ApiResponse.Fail(result.Error!, ResultCodes.Validation));
    }

    // Always returns 200 even if the email is not registered (User Enumeration Protection),
    // so 400 Bad Request is intentionally omitted.
    [HttpPost("forgot-password")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [SwaggerExample(200, """{"success":true,"message":"لو الإيميل مسجل، هيوصلك كود إعادة التعيين"}""")]
    public async Task<IActionResult> ForgotPassword([FromBody] ForgotPasswordRequest request, CancellationToken ct)
    {
        await _authService.ForgotPasswordAsync(request, ct);
        return Ok(ApiResponse.Ok("لو الإيميل مسجل، هيوصلك كود إعادة التعيين"));
    }

    [HttpPost("verify-reset-otp")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse<VerifyResetOtpResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<VerifyResetOtpResponse>), StatusCodes.Status400BadRequest)]
    [SwaggerExample(200, """{"success":true,"message":"الكود صحيح","data":{"resetToken":"xY9k2mP7qzR4tL...","resetTokenExpiresAt":"2026-09-10T12:10:00Z"}}""")]
    [SwaggerExample(400, """{"success":false,"message":"الكود منتهي أو غير صالح، اطلب كود جديد","code":"Validation"}""")]
    public async Task<IActionResult> VerifyResetOtp([FromBody] VerifyResetOtpRequest request, CancellationToken ct)
    {
        var result = await _authService.VerifyResetOtpAsync(request, ct);
        return result.IsSuccess
            ? Ok(ApiResponse<VerifyResetOtpResponse>.Ok(result.Value!, "الكود صحيح"))
            : BadRequest(ApiResponse<VerifyResetOtpResponse>.Fail(result.Error!, ResultCodes.Validation));
    }

    [HttpPost("reset-password")]
    [AllowAnonymous]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse), StatusCodes.Status400BadRequest)]
    [SwaggerExample(200, """{"success":true,"message":"تم تغيير كلمة المرور بنجاح"}""")]
    [SwaggerExample(400, """{"success":false,"message":"جلسة إعادة التعيين منتهية أو غير صالحة، ابدأ من كود جديد","code":"Validation"}""")]
    public async Task<IActionResult> ResetPassword([FromBody] ResetPasswordRequest request, CancellationToken ct)
    {
        var result = await _authService.ResetPasswordAsync(request, ct);
        return result.IsSuccess
            ? Ok(ApiResponse.Ok("تم تغيير كلمة المرور بنجاح"))
            : BadRequest(ApiResponse.Fail(result.Error!, ResultCodes.Validation));
    }

    /// <summary>
    /// Sets the learner's age after Google Sign-In (which does not collect age during registration).
    /// Extracts <c>userId</c> from the Bearer token claims, so the request body only requires <c>{ "age": ... }</c>.
    /// </summary>
    [HttpPatch("age")]
    [Authorize]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ApiResponse<UserProfileResponse>), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status401Unauthorized)]
    [SwaggerExample(200, """{"success":true,"message":"تم تحديث السن بنجاح","data":{"id":"3fa85f64-5717-4562-b3fc-2c963f66afa6","email":"ahmed@example.com","fullName":"Ahmed Ali","role":"Child","authProvider":"Google","age":12,"isActive":true,"createdAt":"2026-08-01T10:00:00Z","accountType":"Child","accountTypeRequired":false}}""")]
    [SwaggerExample(400, """{"success":false,"message":"سن حساب الطفل لازم يكون بين 6 و 15 سنة","code":"Validation"}""")]
    public async Task<IActionResult> SetAge([FromBody] SetAgeRequest request, CancellationToken ct)
    {
        var userId = User.GetUserId(); 
        var result = await _userService.SetAgeAsync(userId, request, ct);

        return result.IsSuccess
            ? Ok(ApiResponse<UserProfileResponse>.Ok(result.Value!, "تم تحديث السن بنجاح"))
            : BadRequest(ApiResponse<UserProfileResponse>.Fail(result.Error!, ResultCodes.Validation));
    }
}
