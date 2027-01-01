namespace OmniGate.Domain.Interfaces;

/// <summary>Reversible, authenticated encryption for secrets stored at rest.</summary>
public interface ISecretProtector
{
    string Encrypt(string plaintext);

    /// <exception cref="System.Security.Cryptography.CryptographicException">
    /// The payload is malformed, was tampered with, or was encrypted under another key.
    /// </exception>
    string Decrypt(string payload);
}
