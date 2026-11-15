using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Restock.Infrastructure.Integrations;

namespace Restock.UnitTests.Infrastructure;

public sealed class CredentialProtectorTests
{
    private static AesGcmCredentialProtector Protector(string? key = null) =>
        new(Options.Create(new IntegrationsOptions { EncryptionKey = key ?? Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)) }));

    [Fact]
    public void Round_trips_and_never_stores_the_plaintext()
    {
        var protector = Protector();
        const string secret = """{"username":"distributor","password":"S3cret-ERP-pass"}""";

        var stored = protector.Protect(secret);

        Assert.Equal(secret, protector.Unprotect(stored));
        Assert.DoesNotContain("S3cret", Encoding.UTF8.GetString(stored));
    }

    [Fact]
    public void The_same_secret_encrypts_differently_every_time()
    {
        var protector = Protector();
        Assert.NotEqual(protector.Protect("same"), protector.Protect("same"));   // fresh nonce per encryption
    }

    [Fact]
    public void Tampered_ciphertext_is_rejected_not_silently_decrypted()
    {
        var protector = Protector();
        var stored = protector.Protect("password");
        stored[^1] ^= 0xFF;   // flip bits in the ciphertext

        Assert.ThrowsAny<CryptographicException>(() => protector.Unprotect(stored));
    }

    [Fact]
    public void Another_key_cannot_read_it()
    {
        var stored = Protector().Protect("password");
        Assert.ThrowsAny<CryptographicException>(() => Protector().Unprotect(stored));
    }

    [Theory]
    [InlineData("")]
    [InlineData("dG9vLXNob3J0")]   // "too-short"
    public void A_key_that_is_not_32_bytes_fails_validation(string key)
    {
        var results = new IntegrationsOptions { EncryptionKey = key }
            .Validate(new System.ComponentModel.DataAnnotations.ValidationContext(new object()));
        Assert.NotEmpty(results);
    }
}
