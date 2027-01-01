namespace OmniGate.Domain.Enums;

/// <summary>Upstream LLM provider. Persisted by name, so renaming a member needs a data migration.</summary>
public enum ProviderType
{
    Mock,
    OpenAI,
    Groq,
    Gemini,
}
