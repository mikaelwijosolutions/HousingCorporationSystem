using System.Security.Cryptography;
using Fjallsatern.Core.Security;

namespace Fjallsatern.Tests;

public class SecurityTests
{
    private static AesGcmFieldProtector NewProtector() => new(new FieldProtectorOptions
    {
        EncryptionKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
        LookupKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
    });

    [Theory]
    [InlineData("680202-0575", "6802020575")]
    [InlineData("196802020575", "6802020575")]
    [InlineData("19680202-0575", "6802020575")]
    [InlineData("680202", null)]
    [InlineData("", null)]
    public void Normalises_personal_numbers(string input, string? expected) =>
        Assert.Equal(expected, PersonalNumber.Normalise(input));

    [Fact]
    public void Access_and_BankID_formats_give_same_lookup()
    {
        var p = NewProtector();
        Assert.Equal(p.PersonalNumberLookup("680202-0575"), p.PersonalNumberLookup("196802020575"));
        Assert.NotEqual(p.PersonalNumberLookup("680202-0575"), p.PersonalNumberLookup("680202-0583"));
    }

    [Fact]
    public void Encrypt_round_trips_and_is_not_plaintext()
    {
        var p = NewProtector();
        var c = p.Encrypt("680202-0575")!;
        Assert.DoesNotContain("0575", c);
        Assert.NotEqual(c, p.Encrypt("680202-0575")); // random nonce
        Assert.Equal("680202-0575", p.Decrypt(c));
    }
}
