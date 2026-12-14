using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Rwml.Win.Launcher.Services;

internal sealed class LauncherLog(string path)
{
    private const int MaxFileBytes = 2 * 1024 * 1024;
    private const int MaxMessageChars = 16 * 1024;
    private readonly string _archivePath = path + ".1";
    private readonly string _mutexName = @"Local\RWML.Win.Log."
        + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            Path.GetFullPath(path).ToUpperInvariant())));

    public void Write(string message)
    {
        try
        {
            var prefix = "[" + DateTimeOffset.Now.ToString("O", CultureInfo.InvariantCulture) + "] ";
            if (message.Length > MaxMessageChars)
            {
                var length = char.IsHighSurrogate(message[MaxMessageChars - 1])
                    ? MaxMessageChars - 1
                    : MaxMessageChars;
                message = message[..length] + " [truncated]";
            }

            var entry = Encoding.UTF8.GetBytes(prefix + message + Environment.NewLine);
            RunLocked(() => Append(entry));
        }
        catch (Exception)
        {
            // Logging must never break launching.
        }
    }

    public void EnsureExists() => RunLocked(() =>
    {
        if (!File.Exists(path))
        {
            using var stream = OpenForAppend();
        }
    });

    public void Clear() => RunLocked(() =>
    {
        using var stream = new FileStream(path, FileMode.OpenOrCreate, FileAccess.Write, FileShare.Read);
        File.Delete(_archivePath + ".tmp");
        File.Delete(_archivePath);
        stream.SetLength(0);
    });

    private FileStream OpenForAppend() =>
        new(path, FileMode.Append, FileAccess.Write, FileShare.Read);

    private void Append(byte[] entry)
    {
        using (var stream = OpenForAppend())
        {
            if (stream.Length + entry.Length <= MaxFileBytes)
            {
                stream.Write(entry);
                return;
            }
        }

        Rotate();
        using var next = OpenForAppend();
        next.Write(entry);
    }

    private void Rotate()
    {
        if (new FileInfo(path).Length <= MaxFileBytes)
        {
            File.Move(path, _archivePath, overwrite: true);
            return;
        }

        // Migrate an oversized log from an older launcher by keeping its most recent lines.
        var temporaryPath = _archivePath + ".tmp";
        try
        {
            var tail = new byte[MaxFileBytes];
            using (var current = File.OpenRead(path))
            {
                current.Seek(-tail.Length, SeekOrigin.End);
                current.ReadExactly(tail);
            }

            var newline = Array.IndexOf(tail, (byte)'\n');
            var start = newline >= 0 && newline < tail.Length - 1 ? newline + 1 : 0;
            while (start < tail.Length && (tail[start] & 0xC0) == 0x80)
            {
                start++;
            }

            using (var archive = File.Create(temporaryPath))
            {
                archive.Write(tail.AsSpan(start));
            }

            File.Move(temporaryPath, _archivePath, overwrite: true);
            File.Delete(path);
        }
        finally
        {
            File.Delete(temporaryPath);
        }
    }

    private void RunLocked(Action action)
    {
        // The Steam wrapper and the standalone manager can share the same data directory.
        using var mutex = new Mutex(false, _mutexName);
        try
        {
            if (!mutex.WaitOne(TimeSpan.FromMilliseconds(250)))
            {
                throw new IOException("The launcher log is in use.");
            }
        }
        catch (AbandonedMutexException)
        {
            // WaitOne granted ownership after the previous writer exited.
        }

        try
        {
            action();
        }
        finally
        {
            mutex.ReleaseMutex();
        }
    }
}
