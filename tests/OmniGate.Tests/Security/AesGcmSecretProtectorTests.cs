using System.Security.Cryptography;
using Microsoft.Extensions.Options;
using OmniGate.Infrastructure.Security;

namespace OmniGate.Tests.Security;

public class AesGcmSecretProtectorTests
{
    private readonly AesGcmSecretProtector _protector = CreateProtector();

    [Theory]
    [InlineData("")]
    [InlineData("sk-provider-secret")]
    [InlineData("ünïcödé-🔑")]
    public void Decrypt_returns_original_plaintext(string secret) =>
        Assert.Equal(secret, _protector.Decrypt(_protector.Encrypt(secret)));

    [Fact]
    public void Encrypt_uses_a_fresh_nonce_each_time() =>
        Assert.NotEqual(_protector.Encrypt("same"), _protector.Encrypt("same"));

    [Theory]
    [InlineData(0)] // version
    [InlineData(1)] // nonce
    [InlineData(13)] // tag
    [InlineData(29)] // ciphertext
    public void Decrypt_rejects_tampered_payload(int offset)
    {
        var bytes = Convert.FromBase64String(_protector.Encrypt("sk-provider-secret"));
        bytes[offset] ^= 0xFF;

        Assert.ThrowsAny<CryptographicException>(() => _protector.Decrypt(Convert.ToBase64String(bytes)));
    }

    [Fact]
    public void Decrypt_rejects_payload_from_another_key() =>
        Assert.ThrowsAny<CryptographicException>(() => CreateProtector().Decrypt(_protector.Encrypt("secret")));

    [Theory]
    [InlineData("not base64!")]
    [InlineData("AQID")]
    public void Decrypt_rejects_malformed_payload(string payload) =>
        Assert.ThrowsAny<CryptographicException>(() => _protector.Decrypt(payload));

    [Theory]
    [InlineData(0, false)]
    [InlineData(16, false)]
    [InlineData(32, true)]
    [InlineData(33, false)]
    [InlineData(64, false)]
    public void Options_accept_only_256_bit_keys(int keyBytes, bool expected) =>
        Assert.Equal(expected, new EncryptionOptions { MasterKey = Convert.ToBase64String(new byte[keyBytes]) }.IsValid());

    private static AesGcmSecretProtector CreateProtector() =>
        new(Options.Create(new EncryptionOptions
        {
            MasterKey = Convert.ToBase64String(RandomNumberGenerator.GetBytes(AesGcmSecretProtector.KeySize)),
        }));
}
