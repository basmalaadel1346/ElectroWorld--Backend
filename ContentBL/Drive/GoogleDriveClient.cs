using System.Net;
using Google;
using Google.Apis.Auth;
using Google.Apis.Auth.OAuth2;
using Google.Apis.Download;
using Google.Apis.Drive.v3;
using Google.Apis.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace ContentBL.Drive;

/// <summary>
/// <see cref="IDriveClient"/> over Google's Drive API v3, as the platform's SERVICE
/// ACCOUNT. It sees only what an admin explicitly shared with its address, read-only —
/// no user's Drive, no user token, and no Google app verification needed.
///
/// Every call is retried with exponential backoff on a rate limit (403 rate limit, 429)
/// or a 5xx: Drive's quotas are per minute, so waiting is the answer, not failing the
/// import. Shared drives are supported (<c>supportsAllDrives</c>).
/// </summary>
internal sealed class GoogleDriveClient : IDriveClient, IDisposable
{
    private const string ListFields = "nextPageToken, files(id,name,mimeType,size,md5Checksum,version,modifiedTime,shortcutDetails)";
    private const string ItemFields = "id,name,mimeType,size,md5Checksum,version,modifiedTime,shortcutDetails,trashed";

    private readonly DriveService? _drive;
    private readonly DriveSettings _settings;
    private readonly ILogger<GoogleDriveClient> _logger;

    public GoogleDriveClient(IOptions<DriveSettings> options, ILogger<GoogleDriveClient> logger)
    {
        _settings = options.Value;
        _logger = logger;

        if (!_settings.Enabled)
            return;

        var json = !string.IsNullOrWhiteSpace(_settings.ServiceAccountKeyJson)
            ? _settings.ServiceAccountKeyJson
            : !string.IsNullOrWhiteSpace(_settings.ServiceAccountKeyPath) && File.Exists(_settings.ServiceAccountKeyPath)
                ? File.ReadAllText(_settings.ServiceAccountKeyPath)
                : null;

        if (json is null)
        {
            _logger.LogInformation("Google Drive import has no service account key (GoogleDrive:ServiceAccountKeyJson / KeyPath); it is unavailable.");
            return;
        }

        try
        {
            // Typed as a SERVICE ACCOUNT key: GoogleCredential.FromJson accepted any credential
            // type — including "external account" JSON that makes the server fetch tokens from
            // URLs written inside the file — which Google deprecated as a security risk.
            var account = CredentialFactory.FromJson<ServiceAccountCredential>(json);
            var credential = account.ToGoogleCredential().CreateScoped(DriveService.ScopeConstants.DriveReadonly);

            ServiceAccountEmail = account.Id;

            _drive = new DriveService(new BaseClientService.Initializer
            {
                HttpClientInitializer = credential,
                ApplicationName = "ElectroWorld"
            });
        }
        catch (Exception ex)
        {
            // Never the key's content in a log line.
            _logger.LogError(ex, "The Google Drive service account key could not be loaded; Drive import is unavailable.");
        }
    }

    public bool IsConfigured => _drive is not null;

    public string? ServiceAccountEmail { get; }

    public async Task<DriveItem?> GetAsync(string id, CancellationToken ct)
    {
        try
        {
            var file = await RetryAsync(() =>
            {
                var request = Drive.Files.Get(id);
                request.Fields = ItemFields;
                request.SupportsAllDrives = true;
                return request.ExecuteAsync(ct);
            }, ct);

            return file.Trashed == true ? null : Map(file);
        }
        catch (GoogleApiException ex) when (ex.HttpStatusCode is HttpStatusCode.NotFound or HttpStatusCode.Forbidden)
        {
            // Not shared with the service account looks exactly like not existing — on purpose.
            return null;
        }
    }

    public async Task<IReadOnlyList<DriveItem>> ListChildrenAsync(string folderId, CancellationToken ct)
    {
        var items = new List<DriveItem>();
        string? pageToken = null;

        do
        {
            var page = await RetryAsync(() =>
            {
                var request = Drive.Files.List();
                // The id comes from Drive itself (or from DriveIds' strict pattern), so it has no quotes to escape.
                request.Q = $"'{folderId}' in parents and trashed = false";
                request.Fields = ListFields;
                request.PageSize = 1000;
                request.PageToken = pageToken;
                request.SupportsAllDrives = true;
                request.IncludeItemsFromAllDrives = true;
                return request.ExecuteAsync(ct);
            }, ct);

            items.AddRange(page.Files.Select(Map));
            pageToken = page.NextPageToken;
        }
        while (pageToken is not null && items.Count <= _settings.EffectiveMaxFiles);

        return items;
    }

    public async Task<IReadOnlyList<DrivePermission>> ListPermissionsAsync(string id, CancellationToken ct)
    {
        var result = await RetryAsync(() =>
        {
            var request = Drive.Permissions.List(id);
            request.Fields = "permissions(role,type,emailAddress)";
            request.SupportsAllDrives = true;
            return request.ExecuteAsync(ct);
        }, ct);

        return result.Permissions.Select(p => new DrivePermission(p.Role ?? "", p.Type ?? "", p.EmailAddress)).ToList();
    }

    public Task<long> DownloadAsync(string id, Stream destination, long maxBytes, CancellationToken ct) =>
        TransferAsync(() =>
        {
            var request = Drive.Files.Get(id);
            request.SupportsAllDrives = true;
            return (request.MediaDownloader, () => request.DownloadAsync(new LimitedStream(destination, maxBytes), ct));
        }, ct);

    public Task<long> ExportPdfAsync(string id, Stream destination, long maxBytes, CancellationToken ct) =>
        TransferAsync(() =>
        {
            var request = Drive.Files.Export(id, DriveMimeTypes.Pdf);
            return (request.MediaDownloader, () => request.DownloadAsync(new LimitedStream(destination, maxBytes), ct));
        }, ct);

    private async Task<long> TransferAsync(Func<(IMediaDownloader, Func<Task<IDownloadProgress>>)> start, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var (_, run) = start();
            var progress = await run();

            if (progress.Status == DownloadStatus.Completed)
                return progress.BytesDownloaded;

            switch (progress.Exception)
            {
                case LimitExceededException:
                    throw new DriveFileException("الملف أكبر من الحجم المسموح");

                // Drive refuses to export a Doc/Slides file over 10 MB.
                case GoogleApiException api when api.Error?.Errors?.Any(e => e.Reason == "exportSizeLimitExceeded") == true:
                    throw new DriveFileException("ملف Google Docs/Slides أكبر من 10 ميجا بعد التحويل لـ PDF — احفظه PDF في Drive");

                case GoogleApiException api when IsTransient(api) && attempt < _settings.EffectiveMaxRetries:
                    await Task.Delay(Backoff(attempt), ct);
                    continue;

                // Not an outage — this file will not come however often we ask: the file's
                // failure, so the rest of the import goes on instead of retrying forever.
                case GoogleApiException api when !IsTransient(api):
                    throw new DriveFileException(api.HttpStatusCode switch
                    {
                        HttpStatusCode.NotFound => "الملف اتشال من Drive أو مبقاش متشارك مع المنصة",
                        HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized => "المنصة مبقاش ليها صلاحية على الملف ده في Drive",
                        _ => $"Drive رفض تحميل الملف ({(int)api.HttpStatusCode})"
                    });

                case { } other:
                    throw other;

                default:
                    throw new DriveFileException("التحميل من Drive ما اكتملش");
            }
        }
    }

    private async Task<T> RetryAsync<T>(Func<Task<T>> call, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await call();
            }
            catch (GoogleApiException ex) when (IsTransient(ex) && attempt < _settings.EffectiveMaxRetries)
            {
                _logger.LogInformation("Drive call rate limited or failed ({Status}); retrying.", (int)ex.HttpStatusCode);
                await Task.Delay(Backoff(attempt), ct);
            }
        }
    }

    /// <summary>Rate limits (403 userRateLimitExceeded/rateLimitExceeded, 429) and server errors.</summary>
    private static bool IsTransient(GoogleApiException ex) =>
        ex.HttpStatusCode == HttpStatusCode.TooManyRequests
        || (int)ex.HttpStatusCode >= 500
        || (ex.HttpStatusCode == HttpStatusCode.Forbidden
            && ex.Error?.Errors?.Any(e => e.Reason is "rateLimitExceeded" or "userRateLimitExceeded") == true);

    /// <summary>min(2^n seconds + jitter, 32 s) — Google's own recommendation.</summary>
    private static TimeSpan Backoff(int attempt) =>
        TimeSpan.FromMilliseconds(Math.Min(32_000, Math.Pow(2, attempt) * 1000 + Random.Shared.Next(0, 1000)));

    private DriveService Drive => _drive ?? throw new InvalidOperationException("Google Drive is not configured. Check IsConfigured first.");

    private static DriveItem Map(Google.Apis.Drive.v3.Data.File f) => new(
        f.Id, f.Name ?? "", f.MimeType ?? "", f.Size, f.Md5Checksum, f.Version,
        f.ModifiedTimeDateTimeOffset?.UtcDateTime, f.ShortcutDetails?.TargetId);

    public void Dispose() => _drive?.Dispose();

    /// <summary>A write-only stream that refuses to grow past a limit — Drive's declared size is not trusted.</summary>
    private sealed class LimitedStream : Stream
    {
        private readonly Stream _inner;
        private readonly long _limit;
        private long _written;

        public LimitedStream(Stream inner, long limit)
        {
            _inner = inner;
            _limit = limit;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            _written += count;

            if (_written > _limit)
                throw new LimitExceededException();

            _inner.Write(buffer, offset, count);
        }

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
        {
            _written += buffer.Length;

            if (_written > _limit)
                throw new LimitExceededException();

            await _inner.WriteAsync(buffer, cancellationToken);
        }

        public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => _written;
        public override long Position { get => _written; set => throw new NotSupportedException(); }
        public override void Flush() => _inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    private sealed class LimitExceededException : Exception;
}

/// <summary>Validates a "Sign in with Google" ID token against Google's keys and our client id.</summary>
internal sealed class GoogleIdentityVerifier : IGoogleIdentityVerifier
{
    private readonly string? _clientId;

    public GoogleIdentityVerifier(IOptions<DriveSettings> options, Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        var configured = options.Value.SignInClientId;
        _clientId = !string.IsNullOrWhiteSpace(configured) ? configured : configuration["Google:ClientId"];
    }

    public async Task<string?> VerifyAsync(string idToken, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_clientId) || string.IsNullOrWhiteSpace(idToken))
            return null;

        try
        {
            var payload = await GoogleJsonWebSignature.ValidateAsync(idToken,
                new GoogleJsonWebSignature.ValidationSettings { Audience = [_clientId] });

            return payload.EmailVerified ? payload.Email : null;
        }
        catch (InvalidJwtException)
        {
            return null;
        }
    }
}
