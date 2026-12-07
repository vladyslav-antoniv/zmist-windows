using Zmist.Core.Keys;

namespace Zmist.Core.Tests.Keys;

public class KeyVaultTests
{
    [Fact]
    public void MaskedClaudeKeyShowsOnlyThePrefixAndTheLastFour()
    {
        var masked = SecretFormatting.MaskedKey("sk-ant-api03-SECRETMIDDLEPART-3f9a");
        Assert.StartsWith("sk-ant-", masked, StringComparison.Ordinal);
        Assert.EndsWith("3f9a", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET", masked, StringComparison.Ordinal);
        Assert.DoesNotContain("api03", masked, StringComparison.Ordinal);
    }

    [Fact]
    public void AShortKeyIsMaskedCompletely()
    {
        Assert.Equal("••••••••", SecretFormatting.MaskedKey("abcd1234"));
    }

    [Fact]
    public void PastedKeyLosesSurroundingWhitespace()
    {
        Assert.Equal("sk-ant-x", SecretFormatting.CleanedKey("  sk-ant-x \n"));
    }

    [Fact]
    public void ABlankPasteIsAnErrorNotAnEmptyKey()
    {
        Assert.Throws<KeyVaultException>(() => SecretFormatting.CleanedKey(" \n "));
    }

    [Fact]
    public void DeletedSecretReadsAsAbsent()
    {
        var vault = new InMemoryKeyVault(new Dictionary<SecretKind, string> { [SecretKind.ClaudeApiKey] = "a" });
        vault.DeleteSecret(SecretKind.ClaudeApiKey);
        Assert.Null(vault.ReadSecret(SecretKind.ClaudeApiKey));
    }

    [Fact]
    public void CredentialNamesAreTheMacKeychainAccounts()
    {
        Assert.Equal(["claude-api-key", "soniox-api-key", "atlassian-token", "figma-token"], Enum.GetValues<SecretKind>().Select(kind => kind.AccountName()));
    }
}
