namespace OmniGate.Infrastructure.Security;

public class EncryptionOptions
{
    public const string SectionName = "Encryption";

    /// <summary>Base64-encoded 256-bit key.</summary>
    public string MasterKey { get; set; } = "";

    public bool IsValid()
    {
        Span<byte> buffer = stackalloc byte[AesGcmSecretProtector.KeySize + 3];
        return Convert.TryFromBase64String(MasterKey, buffer, out var written)
            && written == AesGcmSecretProtector.KeySize;
    }
}
