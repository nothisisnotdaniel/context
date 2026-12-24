namespace Context;

/// <summary>
/// Reads a file only when it is a seekable file of at most a given size, in managed code only. A path that names a
/// Windows device (<see cref="DeviceNames.IsDevicePath"/>, on every OS) is refused before anything touches it. A file
/// that reports length 0 is returned as empty without being opened: a FIFO always reports 0 when opening it could
/// block (no writer), so a FIFO named like a note never hangs the reader. Anything opened that is not seekable is refused.
/// </summary>
internal static class BoundedFile
{
    /// <summary>
    /// The bytes of <paramref name="path"/>. Throws <see cref="IOException"/> <c>Not a regular file.</c> first, before
    /// any file system call, when the path names a Windows device (<see cref="DeviceNames.IsDevicePath"/>), even when
    /// it does not exist; then <see cref="FileNotFoundException"/> when it is missing,
    /// <see cref="UnauthorizedAccessException"/> when access is denied, <see cref="FileTooLargeException"/> when it is
    /// larger than <paramref name="maxBytes"/>, and <see cref="IOException"/> when it is not seekable or can't be read.
    /// Exception messages are fixed texts.
    /// </summary>
    public static byte[] Read(string path, long maxBytes)
    {
        if (DeviceNames.IsDevicePath(path))
        {
            throw new IOException("Not a regular file.");
        }

        FileInfo info = new FileInfo(path);
        if (!info.Exists)
        {
            throw new FileNotFoundException("No such file.");
        }

        if (info.Length == 0)
        {
            return [];
        }

        if (info.Length > maxBytes)
        {
            throw new FileTooLargeException();
        }

        using FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Read(stream, maxBytes);
    }

    internal static byte[] Read(FileStream stream, long maxBytes)
    {
        if (!stream.CanSeek)
        {
            throw new IOException("Not a regular file.");
        }

        if (stream.Length > maxBytes)
        {
            throw new FileTooLargeException();
        }

        using MemoryStream copy = new MemoryStream();
        byte[] buffer = new byte[81920];
        while (true)
        {
            int read = stream.Read(buffer, 0, buffer.Length);
            if (read == 0)
            {
                break;
            }

            if (copy.Length + read > maxBytes)
            {
                throw new FileTooLargeException();
            }

            copy.Write(buffer, 0, read);
        }

        return copy.ToArray();
    }
}

/// <summary>A file is larger than the cap given to <see cref="BoundedFile.Read"/>. The message is always <c>Too large.</c></summary>
internal sealed class FileTooLargeException : IOException
{
    public FileTooLargeException()
        : base("Too large.")
    {
    }
}
