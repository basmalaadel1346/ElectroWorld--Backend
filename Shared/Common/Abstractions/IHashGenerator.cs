namespace Shared.Common.Abstractions;

/// <summary>
/// Computes a deterministic SHA-256 hash used for refresh tokens and OTPs, enabling
/// direct database lookups by hash (unlike password hashes which are salted and verified only).
/// </summary>
public interface IHashGenerator
{
    string Hash(string value);
}
