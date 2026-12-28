namespace Context;

/// <summary>
/// The backup setting (job 1079) as <see cref="DesktopState.BackupSetting"/> reads it, for the Backup section of the
/// settings.
/// </summary>
internal sealed record BackupView
{
    public BackupView(string? folder, DateTime? lastUtc, bool unreadable)
    {
        Folder = folder;
        LastUtc = lastUtc;
        Unreadable = unreadable;
    }

    /// <summary>The remembered folder, raw, or <c>null</c> while none was chosen.</summary>
    public string? Folder { get; }

    /// <summary>When the last backup was made (UTC), or <c>null</c> before the first one.</summary>
    public DateTime? LastUtc { get; }

    /// <summary>True when <c>settings.json</c> or its <c>backup</c> value can't be read.</summary>
    public bool Unreadable { get; }

    /// <summary>Only the type name, like the other view records.</summary>
    public override string ToString() => nameof(BackupView);
}
