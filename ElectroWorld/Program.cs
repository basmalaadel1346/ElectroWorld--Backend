using AIIntegration;
using AssessmentBL;
using Microsoft.AspNetCore.DataProtection;
using ContentBL;
using ElectroWorld.Api;
using ElectroWorld.BackgroundJobs;
using ElectroWorld.Middleware;
using ElectroWorld.Realtime;
using GamificationBL;
using TutoringBL;
using Microsoft.AspNetCore.Mvc;
using ElectroWorld.Swagger;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using System.Threading.RateLimiting;
using Microsoft.OpenApi.Models;
using Shared;
using Shared.Common.Api;
using Shared.Common.BackgroundWork;
using Shared.Common.Results;
using Shared.Common.Realtime;
using Shared.Users;
using System.Text;
using System.Text.Json.Serialization;
using UsersBL;

var builder = WebApplication.CreateBuilder(args);


builder.WebHost.ConfigureKestrel(options => options.AddServerHeader = false);

// ---------- Services ----------
builder.Services.AddControllers(options =>
{
    
    options.Filters.Add(new ProducesAttribute("application/json"));
})
.AddJsonOptions(options =>
{
    // A null field carries no information, so it is left out of the response
    // entirely rather than serialized as "field": null. Smaller payloads on a
    // phone connection, and a client reading `if ('x' in json)` sees the same
    // thing a client reading `json.x != null` does.
    //
    // Clients must therefore treat an ABSENT field exactly like a null one. Every
    // collection is still serialized (an empty list is a fact, not an absence),
    // and no non-nullable field can disappear.
    options.JsonSerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull;
})
// Replaces ASP.NET Core's ValidationProblemDetails with the API's own envelope,
// so a malformed body cannot produce a response shape no client expects.
.AddUnifiedErrorEnvelope();

// The learner's live channel: background AI work announces itself instead of
// being polled for.
builder.Services.AddSignalR();

// Caching for the shared, non-personal reads only — see ResponseCachingPolicies.
builder.Services.AddOutputCache(options =>
{
    // .Cache() is REQUIRED here, not decoration: the built-in default policy
    // refuses to cache any request that carries an Authorization header, and
    // every endpoint in this API is authenticated — without it these policies
    // would silently cache nothing. The rest of the default policy is kept on
    // purpose, because it is what restricts storage to GET and to 200 responses.
    options.AddPolicy(ResponseCachingPolicies.PublicContent, policy => policy
        .Cache()
        .Expire(ResponseCachingPolicies.PublicContentDuration)
        // The catalogue is localized, so the language must be part of the key or
        // an Arabic response would be served to an English request.
        //
        // The caller is deliberately NOT part of the key: these responses are
        // identical for every learner (no endpoint under this policy reads the
        // user id), which is the only reason they may be shared at all.
        .SetVaryByHeader("Accept-Language")
        .SetVaryByQuery("language", "levelId", "lessonId", "isActive", "pageNumber", "pageSize", "quizType"));

    options.AddPolicy(ResponseCachingPolicies.PerLearner, policy => policy
        .Cache()
        .Expire(ResponseCachingPolicies.PerLearnerDuration)
        // Keyed on the caller's token: without this, one learner's cached wallet
        // would be served to the next learner who asked for the same URL.
        .SetVaryByHeader("Authorization", "Accept-Language")
        .SetVaryByQuery("language"));
});

builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "اكتب التوكن هنا."
    });

    options.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = "Bearer" }
            },
            Array.Empty<string>()
        }
    });

    // Filter order matters and is deliberate:
    //  1. add the error responses every endpoint can return (401/403/500),
    //  2. overlay any per-action [SwaggerExample],
    //  3. strip every media type except application/json — must run LAST so it
    //     also normalizes whatever the first two added.
    options.OperationFilter<DefaultApiResponsesOperationFilter>();
    options.OperationFilter<ResponseExamplesOperationFilter>();
    options.OperationFilter<JsonOnlyOperationFilter>();
});

builder.Services.AddShared(builder.Configuration);
// Encrypts learners' own AI keys (Pro mode). The key ring is persisted so stored keys
// survive a restart: on a server farm, point DataProtection:KeysPath at shared storage
// (or replace this with a key vault) — without the ring the stored keys are unreadable
// and learners must enter them again.
var keysPath = builder.Configuration["DataProtection:KeysPath"];
keysPath = string.IsNullOrWhiteSpace(keysPath) ? "App_Data/dp-keys" : keysPath;
builder.Services.AddDataProtection()
    .SetApplicationName("ElectroWorld")
    .PersistKeysToFileSystem(new DirectoryInfo(Path.IsPathRooted(keysPath)
        ? keysPath
        : Path.Combine(builder.Environment.ContentRootPath, keysPath)));

builder.Services.AddUsersModule(builder.Configuration);
builder.Services.AddContentModule(builder.Configuration);
builder.Services.AddAssessmentModule(builder.Configuration);
builder.Services.AddGamificationModule(builder.Configuration);
builder.Services.AddTutoringModule(builder.Configuration);
builder.Services.AddAiIntegration(builder.Configuration);

// The real transport for ILearnerNotifier, replacing the no-op SharedModule
// registers so the modules run without an API host.
builder.Services.AddSingleton<ILearnerNotifier, SignalRLearnerNotifier>();

// Files behind login: moves anything still under wwwroot/uploads into the private media
// root before the server takes requests. Registered first so it runs first.
builder.Services.AddHostedService<ProtectedMediaMigrator>();

// Where a submitted attempt's AI work goes, and what runs it. Registered as one
// instance behind both the contract and the worker's concrete dependency: the
// queue only works if the writer and the reader are the same object.
builder.Services.AddSingleton<AttemptFollowUpQueue>();
builder.Services.AddSingleton<IAttemptFollowUpQueue>(sp => sp.GetRequiredService<AttemptFollowUpQueue>());
builder.Services.AddHostedService<AttemptFollowUpWorker>();

// Moves quiz attempts left InProgress past Assessment:InProgressAttemptTimeoutMinutes to Abandoned.
builder.Services.AddHostedService<AbandonedQuizAttemptSweeper>();

// Evaluates essay answers with the AI when the submission itself could not, and
// closes the ones that have waited past the grading deadline.
builder.Services.AddHostedService<EssayEvaluationWorker>();

// Writes the AI spend the clients report (aggregated in memory) to Tutoring.AiSpend.
builder.Services.AddHostedService<AiSpendFlushWorker>();

// Retires idle tutoring dialogues and purges transcripts and circuit attempts past
// their retention period (Tutoring:TranscriptRetentionDays, CircuitAttemptRetentionDays).
builder.Services.AddHostedService<TutoringRetentionWorker>();

// Closes game sessions left InProgress past Gamification:GameSessionMaxMinutes and purges
// sessions older than Gamification:GameSessionRetentionDays.
builder.Services.AddHostedService<GameSessionSweepWorker>();

// Reads queued content imports (PDF/ZIP/folder) into an editable preview.
builder.Services.AddHostedService<ImportProcessingWorker>();

// Checks connected Google Drive folders: automatic sync, and the optional daily notification.
builder.Services.AddHostedService<DriveSyncWorker>();

var jwtSettings = builder.Configuration.GetSection(JwtSettings.SectionName).Get<JwtSettings>()
    ?? throw new InvalidOperationException("Jwt section is missing from appsettings.json");

builder.Services.AddAuthentication(options =>
    {
        options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
        options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
    })
    .AddJwtBearer(options =>
    {
        // من غير السطر ده، .NET بيحول أسماء الـ Claims القياسية (زي "sub") لأسماء تانية
        // (ClaimTypes.NameIdentifier) تلقائيًا، وده بيلخبط قراءة الـ Claims. بنسيبها زي
        // ما إحنا كتبناها بالظبط في JwtTokenGenerator.
        options.MapInboundClaims = false;

        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtSettings.Issuer,
            ValidAudience = jwtSettings.Audience,
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSettings.SecretKey))
        };

        // A browser WebSocket cannot send an Authorization header, so the hub's
        // handshake carries the token in the query string instead. Accepted for
        // the hub path ONLY — anywhere else a token in a URL would end up in logs
        // and proxy history.
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];

                if (!string.IsNullOrEmpty(accessToken)
                    && context.HttpContext.Request.Path.StartsWithSegments("/hubs"))
                    context.Token = accessToken;

                return Task.CompletedTask;
            },

            // 401 and 403 in the same envelope as every other failure — what the API
            // reference and the Swagger examples promise (ApiResponseExamples). The
            // framework's default is an empty body, which a client cannot show.
            OnChallenge = async context =>
            {
                context.HandleResponse();

                if (context.Response.HasStarted)
                    return;

                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                context.Response.Headers.WWWAuthenticate = context.AuthenticateFailure is null
                    ? "Bearer"
                    : "Bearer error=\"invalid_token\"";

                await context.Response.WriteAsJsonAsync(ApiResponse<object>.Fail("غير مصرح لك بالوصول", ResultCodes.Unauthorized));
            },
            OnForbidden = async context =>
            {
                if (context.Response.HasStarted)
                    return;

                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(ApiResponse<object>.Fail("ليس لديك صلاحية", ResultCodes.Forbidden));
            }
        };
    });

builder.Services.AddAuthorization();

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy("auth-login", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"login:{ClientIp(httpContext)}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(5),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    
    options.AddPolicy("auth-register", httpContext =>
        RateLimitPartition.GetFixedWindowLimiter(
            partitionKey: $"register:{ClientIp(httpContext)}",
            factory: _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromHours(1),
                QueueLimit = 0,
                AutoReplenishment = true
            }));

    
    options.OnRejected = async (context, ct) =>
    {
        context.HttpContext.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.HttpContext.Response.ContentType = "application/json; charset=utf-8";
        await context.HttpContext.Response.WriteAsJsonAsync(
            ApiResponse<object>.Fail("محاولات كتير في وقت قصير، جرّب تاني بعد شوية", ResultCodes.Validation),
            cancellationToken: ct);
    };
});

var app = builder.Build();

app.Use(async (context, next) =>
{
    var headers = context.Response.Headers;

    headers["X-Content-Type-Options"] = "nosniff";

    headers["X-Frame-Options"] = "DENY";

    headers["Referrer-Policy"] = "no-referrer";

    headers["Permissions-Policy"] = "geolocation=(), microphone=(), camera=()";

    if (context.Request.Path.StartsWithSegments("/api"))
        headers["Content-Security-Policy"] = "default-src 'none'; frame-ancestors 'none'";

    await next();
});


if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "ElectroWorld API v1");

        options.RoutePrefix = string.Empty;

        options.EnablePersistAuthorization();
    });
}

app.UseHttpsRedirection();
app.UseRateLimiter();
app.UseMiddleware<ExceptionMiddleware>();

app.UseWhen(
    context => !context.Request.Path.StartsWithSegments("/uploads"),
    branch => branch.UseStaticFiles());

app.UseAuthentication();

app.UseMiddleware<AiCallerMiddleware>();
app.UseAuthorization();

app.UseOutputCache();

app.MapControllers();
app.MapHub<LearnerHub>("/hubs/learner");
static string ClientIp(HttpContext context) =>
    context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

app.Run();

/// <summary>
/// Makes the entry point visible to <c>WebApplicationFactory&lt;Program&gt;</c>, so the
/// acceptance tests in Tests/Integration.Tests run the real pipeline — routing, JWT
/// authentication, roles, controllers — against a real database.
/// </summary>
public partial class Program;
