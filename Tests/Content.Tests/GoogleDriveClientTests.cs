using System.Security.Cryptography;
using System.Text.Json;
using ContentBL.Drive;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Content.Tests;

/// <summary>
/// Loading the Drive service-account key. Only a real service-account key is accepted:
/// the old loader took any Google credential JSON, including "external account" files that
/// make the server fetch tokens from URLs written inside them — the reason Google
/// deprecated it.
/// </summary>
public sealed class GoogleDriveClientTests
{
    [Fact]
    public void AServiceAccountKeyLoads_AndNamesTheAccountToShareFoldersWith()
    {
        using var client = Client(ServiceAccountJson("importer@volt-test.iam.gserviceaccount.com"));

        Assert.True(client.IsConfigured);
        Assert.Equal("importer@volt-test.iam.gserviceaccount.com", client.ServiceAccountEmail);
    }

    [Fact]
    public void AnyOtherCredentialTypeIsRefused_AndDriveImportReportsItselfUnavailable()
    {
        var externalAccount = JsonSerializer.Serialize(new
        {
            type = "external_account",
            audience = "//iam.googleapis.com/projects/1/locations/global/workloadIdentityPools/p/providers/x",
            subject_token_type = "urn:ietf:params:oauth:token-type:jwt",
            token_url = "https://sts.googleapis.com/v1/token",
            credential_source = new { url = "http://169.254.169.254/latest/meta-data/" }
        });

        using var client = Client(externalAccount);

        Assert.False(client.IsConfigured);
        Assert.Null(client.ServiceAccountEmail);
    }

    [Fact]
    public void NoKeyMeansNotConfigured()
    {
        using var client = Client("");
        Assert.False(client.IsConfigured);
    }

    private static GoogleDriveClient Client(string json) =>
        new(Options.Create(new DriveSettings { ServiceAccountKeyJson = json }), NullLogger<GoogleDriveClient>.Instance);

    private static string ServiceAccountJson(string email)
    {
        using var rsa = RSA.Create(2048);

        return JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["type"] = "service_account",
            ["project_id"] = "volt-test",
            ["private_key_id"] = "0123456789abcdef",
            ["private_key"] = rsa.ExportPkcs8PrivateKeyPem(),
            ["client_email"] = email,
            ["client_id"] = "1234567890",
            ["token_uri"] = "https://oauth2.googleapis.com/token"
        });
    }
}
