using System.Buffers.Binary;
using System.IO.Compression;

namespace Rwml.Win.Core.Launch;

/// <summary>Overrides the desktop RWML directory resolver without changing the installed engine JAR.</summary>
internal sealed class ExtensionDirectoryOverride(string classpathJar) : IDisposable
{
    private const string ManagerClass = "io/github/rwml/core/ExtensionManager.class";

    internal static ExtensionDirectoryOverride Create(string engineJar, string directory)
    {
        using var engine = ZipFile.OpenRead(engineJar);
        var manager = engine.GetEntry(ManagerClass) ?? throw Unsupported();
        using var bytes = new MemoryStream();
        using (var stream = manager.Open()) stream.CopyTo(bytes);
        var replacement = Redirect(bytes.ToArray(), Path.GetFullPath(directory));

        var path = Path.ChangeExtension(LaunchPlan.NewPath(), ".jar");
        var scope = new ExtensionDirectoryOverride(path);
        try
        {
            using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
            using var entry = archive.CreateEntry(ManagerClass).Open();
            entry.Write(replacement);
            return scope;
        }
        catch
        {
            scope.Dispose();
            throw;
        }
    }

    internal void PrependToClasspath(IList<string> arguments)
    {
        var index = arguments.IndexOf("-cp");
        if (index < 0 || index + 1 == arguments.Count) throw Unsupported();
        arguments[index + 1] = classpathJar + Path.PathSeparator + arguments[index + 1];
    }

    public void Dispose()
    {
        try { File.Delete(classpathJar); }
        catch (Exception failure) when (failure is IOException or UnauthorizedAccessException) { }
    }

    private static byte[] Redirect(byte[] bytes, string directory)
    {
        var data = bytes.AsSpan();
        try
        {
            if (!data[..4].SequenceEqual(new byte[] { 0xCA, 0xFE, 0xBA, 0xBE })) throw Unsupported();
            var entries = new Constant[ReadUInt16(data, 8)];
            var offset = 10;
            for (var index = 1; index < entries.Length; index++)
            {
                var tag = data[offset++];
                if (tag == 1)
                {
                    var length = ReadUInt16(data, offset);
                    entries[index] = new Constant(tag, offset, length);
                    offset += 2 + length;
                    continue;
                }

                var size = tag switch
                {
                    7 or 8 or 16 or 19 or 20 => 2,
                    3 or 4 or 9 or 10 or 11 or 12 or 17 or 18 => 4,
                    5 or 6 => 8,
                    15 => 3,
                    _ => throw Unsupported(),
                };
                entries[index] = new Constant(tag, offset, size);
                offset += size;
                if (tag is 5 or 6) index++;
            }

            // Accept the known RWML assignment only: this.extensionDirectory = root.resolve("extensions").
            // Keep the relative data directory and every other class and constant intact.
            var literal = FindUnique(entries, 8, index => Utf8Equals(bytes, entries, ReadUInt16(bytes, index), "extensions"u8));
            var field = FindUnique(entries, 9, index => MatchesMember(bytes, entries, index,
                "io/github/rwml/core/ExtensionManager"u8, "extensionDirectory"u8, "Ljava/nio/file/Path;"u8));
            var resolve = FindUnique(entries, 11, index => MatchesMember(bytes, entries, index,
                "java/nio/file/Path"u8, "resolve"u8, "(Ljava/lang/String;)Ljava/nio/file/Path;"u8));

            var code = literal <= byte.MaxValue
                ? new byte[] { 0x12, (byte)literal }
                : new byte[] { 0x13, (byte)(literal >> 8), (byte)literal };
            byte[] pattern = [.. code, 0xB9, (byte)(resolve >> 8), (byte)resolve, 2, 0,
                0xB5, (byte)(field >> 8), (byte)field];
            var assignment = data[offset..].IndexOf(pattern);
            if (assignment < 0 || assignment != data[offset..].LastIndexOf(pattern))
                throw Unsupported();

            var target = entries[ReadUInt16(data, entries[literal].Offset)];
            var directoryBytes = ModifiedUtf8(directory);
            Span<byte> lengthBytes = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(lengthBytes, checked((ushort)directoryBytes.Length));
            return [.. data[..target.Offset], .. lengthBytes, .. directoryBytes,
                .. data[(target.Offset + 2 + target.Length)..]];
        }
        catch (Exception failure) when (failure is ArgumentOutOfRangeException or IndexOutOfRangeException
            or OverflowException)
        {
            throw Unsupported();
        }
    }

    private static int FindUnique(Constant[] entries, byte tag, Func<int, bool> matches)
    {
        var found = 0;
        for (var index = 1; index < entries.Length; index++)
        {
            if (entries[index].Tag != tag || !matches(entries[index].Offset)) continue;
            if (found != 0) throw Unsupported();
            found = index;
        }

        return found != 0 ? found : throw Unsupported();
    }

    private static bool MatchesMember(ReadOnlySpan<byte> bytes, Constant[] entries, int offset,
        ReadOnlySpan<byte> owner, ReadOnlySpan<byte> name, ReadOnlySpan<byte> signature)
    {
        var ownerInfo = entries[ReadUInt16(bytes, offset)];
        var nameAndType = entries[ReadUInt16(bytes, offset + 2)];
        return Utf8Equals(bytes, entries, ReadUInt16(bytes, ownerInfo.Offset), owner)
            && Utf8Equals(bytes, entries, ReadUInt16(bytes, nameAndType.Offset), name)
            && Utf8Equals(bytes, entries, ReadUInt16(bytes, nameAndType.Offset + 2), signature);
    }

    private static bool Utf8Equals(ReadOnlySpan<byte> bytes, Constant[] entries, int index, ReadOnlySpan<byte> expected)
    {
        var entry = entries[index];
        return entry.Tag == 1 && bytes.Slice(entry.Offset + 2, entry.Length).SequenceEqual(expected);
    }

    private static ushort ReadUInt16(ReadOnlySpan<byte> bytes, int offset) =>
        BinaryPrimitives.ReadUInt16BigEndian(bytes[offset..]);

    private static byte[] ModifiedUtf8(string text)
    {
        // Java class files encode UTF-16 surrogate code units separately.
        var result = new List<byte>(text.Length);
        foreach (var character in text)
        {
            if (character is > '\0' and <= '\x7f') result.Add((byte)character);
            else if (character <= '\x7ff')
            {
                result.Add((byte)(0xc0 | (character >> 6)));
                result.Add((byte)(0x80 | (character & 0x3f)));
            }
            else
            {
                result.Add((byte)(0xe0 | (character >> 12)));
                result.Add((byte)(0x80 | ((character >> 6) & 0x3f)));
                result.Add((byte)(0x80 | (character & 0x3f)));
            }
        }

        return result.ToArray();
    }

    private static NotSupportedException Unsupported() =>
        new("This game-lib.jar does not support direct access to the global extensions directory. "
            + "Install a compatible RWML engine or select the game's extensions directory.");

    private readonly record struct Constant(byte Tag, int Offset, int Length);
}