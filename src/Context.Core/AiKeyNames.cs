namespace Context;

/// <summary>The key store item of the Claude API key (job 1087), and what counts as a key.</summary>
internal static class AiKeyNames
{
    /// <summary>The macOS Keychain service of the generic password that holds the key.</summary>
    public const string MacService = "Context Claude API key";

    /// <summary>The Windows Credential Manager target that holds the key.</summary>
    public const string WindowsTarget = "Context/ClaudeApiKey";

    /// <summary>The longest key that is stored or sent.</summary>
    public const int MaxLength = 256;

    /// <summary>True for 1 to <see cref="MaxLength"/> printable ASCII characters without a space.</summary>
    public static bool IsValidKey(string? key) =>
        key is { Length: > 0 and <= MaxLength } && key.All(c => c is > ' ' and <= '~');
}
