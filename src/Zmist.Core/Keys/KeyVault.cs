namespace Zmist.Core.Keys;

/// <summary>The secrets Zmist keeps. Each one lives only in Windows Credential Manager.</summary>
public enum SecretKind
{
    ClaudeApiKey,
    SonioxApiKey,
    /// <summary>Work tools: OAuth access tokens for the MCP servers.</summary>
    AtlassianToken,
    FigmaToken,
}

public static class SecretKinds
{
    /// <summary>The Mac Keychain account name; the Windows credential is <c>Zmist/&lt;this&gt;</c>.</summary>
    public static string AccountName(this SecretKind kind) => kind switch
    {
        SecretKind.ClaudeApiKey => "claude-api-key",
        SecretKind.SonioxApiKey => "soniox-api-key",
        SecretKind.AtlassianToken => "atlassian-token",
        SecretKind.FigmaToken => "figma-token",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };
}

/// <summary>Credential Manager refused, or an empty key was saved.</summary>
public sealed class KeyVaultException(string message) : Exception(message);

/// <summary>Where API keys are stored. The app uses Credential Manager; tests use memory.</summary>
public interface IKeyVault
{
    /// <summary><c>null</c> means no key was ever saved. A store failure throws.</summary>
    string? ReadSecret(SecretKind kind);

    void SaveSecret(string value, SecretKind kind);

    void DeleteSecret(SecretKind kind);
}

public static class SecretFormatting
{
    /// <summary>What a pasted key looks like on screen: the prefix and the last four characters, never the middle.</summary>
    public static string MaskedKey(string key)
    {
        const int visibleTail = 4;
        const string knownPrefix = "sk-ant-";
        if (key.Length <= visibleTail * 2)
        {
            return new string('•', key.Length);
        }
        var prefix = key.StartsWith(knownPrefix, StringComparison.Ordinal) ? knownPrefix : "";
        return prefix + new string('•', 16) + key[^visibleTail..];
    }

    /// <summary>Removes whitespace and line breaks that come along with a paste.</summary>
    public static string CleanedKey(string pasted)
    {
        var cleaned = pasted.Trim();
        if (cleaned.Length == 0)
        {
            throw new KeyVaultException("The key is empty.");
        }
        return cleaned;
    }
}

/// <summary>A vault that forgets everything on quit. For tests and previews.</summary>
public sealed class InMemoryKeyVault : IKeyVault
{
    private readonly Lock _lock = new();
    private readonly Dictionary<SecretKind, string> _secrets;

    public InMemoryKeyVault(IReadOnlyDictionary<SecretKind, string>? secrets = null)
    {
        _secrets = secrets is null ? [] : new Dictionary<SecretKind, string>(secrets);
    }

    public string? ReadSecret(SecretKind kind)
    {
        lock (_lock)
        {
            return _secrets.GetValueOrDefault(kind);
        }
    }

    public void SaveSecret(string value, SecretKind kind)
    {
        lock (_lock)
        {
            _secrets[kind] = value;
        }
    }

    public void DeleteSecret(SecretKind kind)
    {
        lock (_lock)
        {
            _secrets.Remove(kind);
        }
    }
}
