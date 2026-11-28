using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Shared.Users;

namespace Shared.Tutoring;

/// <summary>
/// HMAC-SHA256 over "scope:userId", keyed by a server secret, rendered as 32
/// lowercase hex characters.
///
/// HMAC rather than a plain hash: a bare SHA-256 of a GUID is trivially
/// brute-forced — the whole input space is 128 bits of *known format*, and anyone
/// holding our user ids could confirm a match. Keying it means the vendor cannot
/// test a guess without the secret.
///
/// The secret is the JWT signing key, which is already required to exist, already
/// held out of source control, and already rotated as a security operation — so a
/// rotation orphans every id we have ever sent, which is the behaviour we want and
/// one fewer secret to manage. If the two lifecycles ever need to diverge, give
/// this its own key and nothing else changes.
/// </summary>
public sealed class HmacLearnerPseudonym : ILearnerPseudonym
{
    /// <summary>
    /// 32 hex characters = 128 bits, far inside the field's 1–100 limit and far
    /// beyond collision range for any realistic number of learners.
    /// </summary>
    private const int HexLength = 32;

    private readonly byte[] _key;

    public HmacLearnerPseudonym(IOptions<JwtSettings> jwt)
    {
        ArgumentNullException.ThrowIfNull(jwt);

        var secret = jwt.Value.SecretKey;

        if (string.IsNullOrWhiteSpace(secret))
            throw new InvalidOperationException(
                "Jwt:SecretKey is required: it keys the learner pseudonyms sent to the AI service. "
              + "Without it a real user id would have to be sent instead, which is not acceptable.");

        _key = Encoding.UTF8.GetBytes(secret);
    }

    public string For(Guid userId, string scope)
    {
        if (string.IsNullOrWhiteSpace(scope))
            throw new ArgumentException(
                "A pseudonym must be scoped, so two features' ids cannot be joined by the receiver.",
                nameof(scope));

        // The scope is part of the MESSAGE, not a suffix on the output: that is
        // what makes ids from different scopes unlinkable rather than merely
        // different-looking.
        var message = Encoding.UTF8.GetBytes($"{scope.Trim().ToLowerInvariant()}:{userId:N}");

        var mac = HMACSHA256.HashData(_key, message);

        return Convert.ToHexString(mac).ToLowerInvariant()[..HexLength];
    }
}
