using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Shared.Users;
using UsersDA.Context;
using UsersDA.Entities;

namespace Integration.Tests;

/// <summary>
/// The real application — routing, JWT authentication, roles, controllers, every module —
/// on the throwaway test database. No background workers (they would poll the database,
/// and the media migrator would move files), and a temporary media root.
/// </summary>
public sealed class VoltApp : WebApplicationFactory<Program>
{
    public const string JwtSecret = "integration-tests-secret-key-that-is-long-enough-1234567890";

    private readonly string _connectionString;
    private readonly IReadOnlyDictionary<string, string?> _settings;
    private readonly Action<IServiceCollection>? _services;
    private readonly string _mediaRoot = Path.Combine(Path.GetTempPath(), "volt-media-" + Guid.NewGuid().ToString("N"));

    /// <param name="settings">Extra configuration, e.g. <c>Tutoring:RejectUnknownCircuitCodes</c> = "true".</param>
    /// <param name="services">Replacements for external services (a scripted Google Drive, a fake AI …).</param>
    public VoltApp(
        string connectionString,
        IReadOnlyDictionary<string, string?>? settings = null,
        Action<IServiceCollection>? services = null)
    {
        _connectionString = connectionString;
        _settings = settings ?? new Dictionary<string, string?>();
        _services = services;
    }

    /// <summary>The private media root of this app instance (originals, lesson images).</summary>
    public string MediaRoot => _mediaRoot;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // "Testing": neither appsettings.Development.json (which points at a live AI
        // service) nor Production is loaded.
        builder.UseEnvironment("Testing");

        // UseSetting, not ConfigureAppConfiguration: Program.cs reads the JWT settings
        // before Build(), and only host settings are visible that early.
        builder.UseSetting("ConnectionStrings:DefaultConnection", _connectionString);
        builder.UseSetting("Jwt:SecretKey", JwtSecret);
        builder.UseSetting("Jwt:Issuer", "ElectroWorld");
        builder.UseSetting("Jwt:Audience", "ElectroWorld.Clients");
        builder.UseSetting("Media:RootPath", _mediaRoot);
        builder.UseSetting("DataProtection:KeysPath", Path.Combine(_mediaRoot, "dp-keys"));

        foreach (var (key, value) in _settings)
            builder.UseSetting(key, value);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IHostedService>();
            _services?.Invoke(services);
        });
    }

    /// <summary>Creates a user row and returns a client signed in as them.</summary>
    public async Task<ApiClient> SignInAsync(string role, string? accountType = null, string? email = null, int? age = null)
    {
        var id = Guid.NewGuid();

        using (var scope = Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<UsersDbContext>();

            db.Users.Add(new User
            {
                Id = id,
                Email = email ?? $"{id:N}@test.volt",
                FullName = $"Test {role}",
                Role = role,
                AuthProvider = "Email",
                Age = age,
                IsActive = true,
                AccountType = accountType,
                AccountTypeChosenAt = accountType is null ? null : DateTime.UtcNow,
                CreatedAt = DateTime.UtcNow
            });

            await db.SaveChangesAsync();
        }

        return ClientFor(id, role);
    }

    /// <summary>A client with a token for an existing user, in the role given (e.g. after a role change).</summary>
    public ApiClient ClientFor(Guid userId, string role)
    {
        var tokens = Services.GetRequiredService<IJwtTokenGenerator>();
        var (token, _) = tokens.GenerateAccessToken(userId, role, "Email");

        var http = CreateClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);

        return new ApiClient(http, userId);
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);

        try
        {
            if (Directory.Exists(_mediaRoot))
                Directory.Delete(_mediaRoot, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}

/// <summary>An HttpClient that speaks the API's envelope: <c>{ success, message, data }</c>.</summary>
public sealed class ApiClient
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public ApiClient(HttpClient http, Guid userId)
    {
        Http = http;
        UserId = userId;
    }

    public HttpClient Http { get; }

    public Guid UserId { get; }

    public async Task<(HttpStatusCode Status, JsonElement Data)> SendAsync(HttpMethod method, string url, object? body = null)
    {
        using var request = new HttpRequestMessage(method, url);

        if (body is not null)
            request.Content = JsonContent.Create(body, options: Json);

        using var response = await Http.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();

        if (string.IsNullOrWhiteSpace(text))
            return (response.StatusCode, default);

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement.Clone();

        // The envelope's data when there is one; the raw body otherwise (a few endpoints
        // return their DTO directly).
        var data = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var inner) ? inner : root;

        return (response.StatusCode, data);
    }

    public Task<(HttpStatusCode Status, JsonElement Data)> GetAsync(string url) => SendAsync(HttpMethod.Get, url);

    public Task<(HttpStatusCode Status, JsonElement Data)> PostAsync(string url, object? body = null) => SendAsync(HttpMethod.Post, url, body ?? new { });

    public Task<(HttpStatusCode Status, JsonElement Data)> PutAsync(string url, object body) => SendAsync(HttpMethod.Put, url, body);

    public Task<(HttpStatusCode Status, JsonElement Data)> PatchAsync(string url, object body) => SendAsync(HttpMethod.Patch, url, body);

    public Task<(HttpStatusCode Status, JsonElement Data)> DeleteAsync(string url) => SendAsync(HttpMethod.Delete, url);

    /// <summary>Calls and asserts success, returning <c>data.id</c>.</summary>
    public async Task<int> CreateAsync(string url, object body)
    {
        var (status, data) = await PostAsync(url, body);
        Assert.True(status == HttpStatusCode.OK, $"POST {url} → {(int)status}: {data}");
        return data.GetProperty("id").GetInt32();
    }

    public async Task OkAsync(HttpMethod method, string url, object? body = null)
    {
        var (status, data) = await SendAsync(method, url, body);
        Assert.True(status == HttpStatusCode.OK, $"{method} {url} → {(int)status}: {data}");
    }
}
