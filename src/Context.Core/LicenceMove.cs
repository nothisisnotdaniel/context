namespace Context;

/// <summary>How <see cref="LicenceMove.Run"/> ended. No outcome carries the key.</summary>
internal enum LicenceMoveOutcome
{
    /// <summary>One of the two stores is not supported here; nothing else was called.</summary>
    Unsupported,

    /// <summary>The old item holds no key (or text that is not shaped like one); nothing was written.</summary>
    NothingToMove,

    /// <summary>The new item already holds a key; nothing was written or deleted.</summary>
    AlreadyMoved,

    /// <summary>The key was written to the new item, read back equal, and the old item deleted.</summary>
    Moved,

    /// <summary>The key was written and read back equal, but the old item could not be deleted (it is kept).</summary>
    MovedOldKept,

    /// <summary>The new store refuses writes in this run (the shared <c>dotnet</c> host); the old item is kept.</summary>
    Refused,

    /// <summary>A read, the write or the read-back failed; the old item is kept.</summary>
    Failed,
}

/// <summary>
/// Moves the licence key from the old licence item to the Context Pro item (job 634), once at start. The old item is
/// deleted only after the new one reads back exactly the key that was written, so a failure never loses the key. It
/// never throws, never logs, and the key appears in no outcome or message.
/// </summary>
internal static class LicenceMove
{
    /// <summary>
    /// Moves the key from <paramref name="old"/> to <paramref name="target"/>: nothing is touched when either store is
    /// unsupported, the target already holds a key, the target refuses writes in this run or the old item is empty.
    /// A read-back that differs or fails removes the half-written target item again (best effort), so the next start
    /// tries anew; the old item is kept in every case but <see cref="LicenceMoveOutcome.Moved"/>.
    /// </summary>
    public static LicenceMoveOutcome Run(ILicenceStore target, ILicenceStore old)
    {
        try
        {
            if (!target.IsSupported || !old.IsSupported)
            {
                return LicenceMoveOutcome.Unsupported;
            }

            if (!string.IsNullOrEmpty(target.Read()))
            {
                return LicenceMoveOutcome.AlreadyMoved;
            }

            if (target.WriteRefusal is not null)
            {
                return LicenceMoveOutcome.Refused;
            }

            string? key = old.Read();
            if (key is null || !LooksLikeAKey(key))
            {
                return LicenceMoveOutcome.NothingToMove;
            }

            target.Write(key);
            if (!ReadsBack(target, key))
            {
                RemoveQuietly(target);
                return LicenceMoveOutcome.Failed;
            }

            try
            {
                old.Delete();
            }
            catch (Exception)
            {
                return LicenceMoveOutcome.MovedOldKept;
            }

            return LicenceMoveOutcome.Moved;
        }
        catch (Exception)
        {
            return LicenceMoveOutcome.Failed;
        }
    }

    // Only text shaped like a key is moved (prefix, length), so a planted item is never copied into the new one; Pro
    // still verifies whatever is stored on every read.
    private static bool LooksLikeAKey(string key) =>
        key.Length <= LicenceKey.MaxLength
        && key.StartsWith(LicenceKey.Prefix, StringComparison.Ordinal);

    // True when the target now holds exactly the key; a read that throws counts as false.
    private static bool ReadsBack(ILicenceStore target, string key)
    {
        try
        {
            return string.Equals(target.Read(), key, StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void RemoveQuietly(ILicenceStore target)
    {
        try
        {
            target.Delete();
        }
        catch (Exception)
        {
            // The next start finds a key there and stops (AlreadyMoved); the old item is still kept.
        }
    }
}
