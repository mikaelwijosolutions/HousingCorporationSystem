using System.Security.Cryptography;
using System.Text;

namespace Fjallsatern.Core.Security;

/// <summary>Encrypts sensitive columns at rest and makes keyed lookup hashes for personnummer.</summary>
public interface IFieldProtector
{
    string? Encrypt(string? plain);
    string? Decrypt(string? cipher);
    /// <summary>Keyed hash of a personnummer, independent of format (with or without century and dash).</summary>
    string? PersonalNumberLookup(string? personalNumber);
    /// <summary>Keyed hash (HMAC-SHA256, hex) of any text, for comparing values without storing them.</summary>
    string KeyedHash(string value);
}

public sealed class FieldProtectorOptions
{
    /// <summary>Base64 of 32 random bytes for AES-256-GCM. Keep it in a secret store, never in git.</summary>
    public string EncryptionKey { get; set; } = "";
    /// <summary>Base64 of 32 random bytes for HMAC-SHA256 lookups.</summary>
    public string LookupKey { get; set; } = "";
}

public sealed class AesGcmFieldProtector : IFieldProtector
{
    private const byte Version = 1;
    private readonly byte[] _encKey;
    private readonly byte[] _lookupKey;

    public AesGcmFieldProtector(FieldProtectorOptions options)
    {
        _encKey = ParseKey(options.EncryptionKey, nameof(options.EncryptionKey));
        _lookupKey = ParseKey(options.LookupKey, nameof(options.LookupKey));
    }

    private static byte[] ParseKey(string value, string name)
    {
        byte[] key;
        try { key = Convert.FromBase64String(value); }
        catch (FormatException) { throw new InvalidOperationException($"Security:{name} is not valid base64."); }
        if (key.Length != 32) throw new InvalidOperationException($"Security:{name} must be 32 bytes (base64).");
        return key;
    }

    public string? Encrypt(string? plain)
    {
        if (string.IsNullOrWhiteSpace(plain)) return null;
        var data = Encoding.UTF8.GetBytes(plain.Trim());
        var output = new byte[1 + 12 + 16 + data.Length];
        output[0] = Version;
        var nonce = output.AsSpan(1, 12);
        RandomNumberGenerator.Fill(nonce);
        using var aes = new AesGcm(_encKey, 16);
        aes.Encrypt(nonce, data, output.AsSpan(29), output.AsSpan(13, 16));
        return Convert.ToBase64String(output);
    }

    public string? Decrypt(string? cipher)
    {
        if (string.IsNullOrEmpty(cipher)) return null;
        var input = Convert.FromBase64String(cipher);
        if (input.Length < 29 || input[0] != Version) throw new CryptographicException("Unknown ciphertext format.");
        var plain = new byte[input.Length - 29];
        using var aes = new AesGcm(_encKey, 16);
        aes.Decrypt(input.AsSpan(1, 12), input.AsSpan(29), input.AsSpan(13, 16), plain);
        return Encoding.UTF8.GetString(plain);
    }

    public string? PersonalNumberLookup(string? personalNumber)
    {
        var normalised = PersonalNumber.Normalise(personalNumber);
        if (normalised is null) return null;
        return Convert.ToHexString(HMACSHA256.HashData(_lookupKey, Encoding.ASCII.GetBytes(normalised)));
    }

    public string KeyedHash(string value)
    {
        // Prefixed so a hash can never equal a personnummer lookup of the same text.
        return Convert.ToHexString(HMACSHA256.HashData(_lookupKey, Encoding.UTF8.GetBytes("hash:" + value)));
    }
}

public static class FieldProtectorExtensions
{
    public const string Unreadable = "(kan inte läsas)";

    /// <summary>
    /// Decrypts for display. A value encrypted with another key (or damaged) gives <see cref="Unreadable"/>
    /// instead of an exception, so one bad row can't break a page.
    /// </summary>
    public static string? DecryptForDisplay(this IFieldProtector protector, string? cipher)
    {
        try { return protector.Decrypt(cipher); }
        catch (Exception ex) when (ex is CryptographicException or FormatException) { return Unreadable; }
    }
}

public static class PersonalNumber
{
    /// <summary>
    /// Reduces a personnummer to its 10 digits (YYMMDDNNNN). Access stores YYMMDD-NNNN,
    /// BankID returns YYYYMMDDNNNN; both normalise to the same value. Returns null if not 10 or 12 digits.
    /// </summary>
    public static string? Normalise(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var digits = new string(value.Where(char.IsAsciiDigit).ToArray());
        return digits.Length switch
        {
            10 => digits,
            12 => digits[2..],
            _ => null,
        };
    }
}
