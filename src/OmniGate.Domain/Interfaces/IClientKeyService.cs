namespace OmniGate.Domain.Interfaces;

/// <summary>Issues client API keys and computes the hash they are stored and looked up by.</summary>
public interface IClientKeyService
{
    /// <summary>Creates a new key. The plaintext must be shown once and never persisted.</summary>
    GeneratedClientKey Generate();

    string Hash(string plaintextKey);
}

public sealed record GeneratedClientKey(string PlaintextKey, string Hash, string Prefix);
