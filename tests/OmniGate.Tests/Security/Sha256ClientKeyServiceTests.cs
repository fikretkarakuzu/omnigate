using OmniGate.Infrastructure.Security;

namespace OmniGate.Tests.Security;

public class Sha256ClientKeyServiceTests
{
    private readonly Sha256ClientKeyService _service = new();

    [Fact]
    public void Hash_matches_known_sha256_vector() =>
        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", _service.Hash("abc"));

    [Fact]
    public void Generate_returns_unique_keys_with_matching_hash_and_prefix()
    {
        var first = _service.Generate();
        var second = _service.Generate();

        Assert.NotEqual(first.PlaintextKey, second.PlaintextKey);
        Assert.StartsWith("og-", first.PlaintextKey);
        Assert.StartsWith(first.Prefix, first.PlaintextKey);
        Assert.Equal(_service.Hash(first.PlaintextKey), first.Hash);
    }
}
