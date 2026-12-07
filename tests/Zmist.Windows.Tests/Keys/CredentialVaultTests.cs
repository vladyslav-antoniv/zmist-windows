using Zmist.Core.Keys;
using Zmist.Windows.Keys;

namespace Zmist.Windows.Tests.Keys;

/// <summary>Real Credential Manager, under a prefix of its own so a developer's keys are never touched. The keys are made up.</summary>
public sealed class CredentialVaultTests : IDisposable
{
    private readonly CredentialVault _vault = new($"ZmistTest-{Guid.NewGuid():N}");

    public void Dispose()
    {
        foreach (var kind in Enum.GetValues<SecretKind>())
        {
            _vault.DeleteSecret(kind);
        }
    }

    [Fact]
    public void AKeyNeverSavedIsNullNotAnError() => Assert.Null(_vault.ReadSecret(SecretKind.ClaudeApiKey));

    [Fact]
    public void ASavedKeyIsReadBackExactly()
    {
        _vault.SaveSecret("  sk-ant-test-ключ-0000  \n", SecretKind.ClaudeApiKey);
        Assert.Equal("sk-ant-test-ключ-0000", _vault.ReadSecret(SecretKind.ClaudeApiKey));
        Assert.Null(_vault.ReadSecret(SecretKind.SonioxApiKey));
    }

    [Fact]
    public void SavingAgainReplacesTheKey()
    {
        _vault.SaveSecret("first-made-up-key", SecretKind.SonioxApiKey);
        _vault.SaveSecret("second-made-up-key", SecretKind.SonioxApiKey);
        Assert.Equal("second-made-up-key", _vault.ReadSecret(SecretKind.SonioxApiKey));
    }

    [Fact]
    public void ADeletedKeyIsGoneAndDeletingTwiceIsFine()
    {
        _vault.SaveSecret("made-up-key", SecretKind.ClaudeApiKey);
        _vault.DeleteSecret(SecretKind.ClaudeApiKey);
        Assert.Null(_vault.ReadSecret(SecretKind.ClaudeApiKey));
        _vault.DeleteSecret(SecretKind.ClaudeApiKey);
    }

    [Fact]
    public void AnEmptyKeyIsRefused() => Assert.Throws<KeyVaultException>(() => _vault.SaveSecret("   ", SecretKind.ClaudeApiKey));
}
