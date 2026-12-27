using System.Reflection;

namespace Context;

/// <summary>
/// The changelog this build of the desktop app ships (job 1062): the version it was released as and the text of the
/// repository's <c>CHANGELOG.md</c>. Only a build made with <c>-p:Version=X.Y.Z</c> has a version here (see
/// <c>ReleaseVersion</c> in <c>Context.Desktop.csproj</c>); a develop build, <c>dotnet run</c> and a test build have none,
/// and then no changelog note is written.
/// </summary>
internal sealed class ShippedChangelog
{
    /// <summary>The embedded changelog's resource name.</summary>
    public const string ResourceName = "CHANGELOG.md";

    /// <summary>The key of the assembly metadata that holds the released version.</summary>
    public const string VersionKey = "ReleaseVersion";

    /// <param name="version">The released version; anything but a plain <c>X.Y.Z</c> counts as none.</param>
    /// <param name="text">The changelog's text, or <c>null</c> when the build has none.</param>
    public ShippedChangelog(string? version, string? text)
    {
        Version = ChangelogNotes.ParseVersion(version);
        Text = text ?? string.Empty;
    }

    /// <summary>The released version, or <c>null</c> for a build that is no proper release.</summary>
    public Version? Version { get; }

    /// <summary>The changelog's text; empty when the build has none.</summary>
    public string Text { get; }

    /// <summary>What <paramref name="assembly"/> ships.</summary>
    public static ShippedChangelog Of(Assembly assembly)
    {
        string? version = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == VersionKey)?.Value;
        using Stream? stream = assembly.GetManifestResourceStream(ResourceName);
        if (stream is null)
        {
            return new ShippedChangelog(version, null);
        }

        using StreamReader reader = new StreamReader(stream);
        return new ShippedChangelog(version, reader.ReadToEnd());
    }
}
