using System.Globalization;
using System.Text;

namespace Rwml.Win.Core.Properties;

/// <summary>
/// Reads and writes Java <c>.properties</c> files.
/// <para>
/// Java stores properties as ISO-8859-1 with <c>\uXXXX</c> escapes. Extension descriptors are
/// loaded through a UTF-8 reader in RWML, so <see cref="LoadText"/> is provided for those.
/// The state files written by RWML use <see cref="JavaProperties"/> defaults so they remain
/// readable by the original Java implementation.
/// </para>
/// </summary>
public sealed class JavaProperties
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, string> Values => _values;

    public IEnumerable<string> Names => _values.Keys;

    public string? Get(string key) => _values.TryGetValue(key, out var value) ? value : null;

    public string Get(string key, string fallback) => _values.TryGetValue(key, out var value) ? value : fallback;

    public void Set(string key, string value) => _values[key] = value;

    public bool Remove(string key) => _values.Remove(key);

    public static JavaProperties LoadFile(string path, bool utf8 = false)
    {
        var bytes = File.ReadAllBytes(path);
        return utf8 ? LoadText(new UTF8Encoding(false).GetString(bytes)) : LoadBytes(bytes);
    }

    public static JavaProperties LoadBytes(byte[] bytes)
    {
        // Java's Properties.load(InputStream) interprets bytes as ISO-8859-1 and then decodes
        // \uXXXX escapes. Constructing a string from Latin-1 reproduces that exactly.
        var text = Encoding.Latin1.GetString(bytes);
        return LoadText(text);
    }

    public static JavaProperties Load(Stream stream, Encoding? encoding = null)
    {
        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        var bytes = memory.ToArray();
        if (encoding is null)
        {
            return LoadBytes(bytes);
        }

        return LoadText(encoding.GetString(bytes));
    }

    public static JavaProperties LoadText(string text)
    {
        var result = new JavaProperties();
        var logical = new StringBuilder();
        using var reader = new StringReader(text);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (logical.Length == 0)
            {
                var trimmed = line.TrimStart(' ', '\t', '\f');
                if (trimmed.Length == 0 || trimmed[0] is '#' or '!')
                {
                    continue;
                }
            }

            var continuation = HasContinuation(line);
            logical.Append(continuation ? line[..^1] : line);
            if (continuation)
            {
                continue;
            }

            ParseLine(logical.ToString(), result);
            logical.Clear();
        }

        if (logical.Length > 0)
        {
            ParseLine(logical.ToString(), result);
        }

        return result;
    }

    private static bool HasContinuation(string line)
    {
        var slashes = 0;
        for (var index = line.Length - 1; index >= 0 && line[index] == '\\'; index--)
        {
            slashes++;
        }

        return slashes % 2 == 1;
    }

    private static void ParseLine(string line, JavaProperties target)
    {
        var index = 0;
        while (index < line.Length && IsPropertyWhitespace(line[index]))
        {
            index++;
        }

        if (index >= line.Length || line[index] is '#' or '!')
        {
            return;
        }

        var key = new StringBuilder();
        var value = new StringBuilder();
        var escaped = false;
        var separatorSeen = false;

        while (index < line.Length)
        {
            var character = line[index++];
            if (escaped)
            {
                var destination = separatorSeen ? value : key;
                if (character == 'u')
                {
                    // Java tolerates malformed escapes by keeping the literal text; do the same.
                    if (index + 4 <= line.Length
                        && int.TryParse(line.AsSpan(index, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code))
                    {
                        destination.Append((char)code);
                        index += 4;
                    }
                    else
                    {
                        destination.Append('u');
                    }
                }
                else
                {
                    destination.Append(Unescape(character));
                }

                escaped = false;
                continue;
            }

            if (character == '\\')
            {
                escaped = true;
                continue;
            }

            if (!separatorSeen && IsSeparator(character))
            {
                separatorSeen = true;
                while (index < line.Length && IsPropertyWhitespace(line[index]))
                {
                    index++;
                }

                // A whitespace separator may be followed by '=' or ':'; Java skips both plus any
                // whitespace after them. This keeps "key : value" free of a leading space.
                if (character is ' ' or '\t' or '\f'
                    && index < line.Length && line[index] is '=' or ':')
                {
                    index++;
                    while (index < line.Length && IsPropertyWhitespace(line[index]))
                    {
                        index++;
                    }
                }

                continue;
            }

            if (separatorSeen)
            {
                value.Append(character);
            }
            else
            {
                key.Append(character);
            }
        }

        if (escaped)
        {
            (separatorSeen ? value : key).Append('\\');
        }

        target._values[key.ToString()] = value.ToString();
    }

    private static char Unescape(char character) => character switch
    {
        't' => '\t',
        'n' => '\n',
        'r' => '\r',
        'f' => '\f',
        _ => character,
    };

    private static bool IsPropertyWhitespace(char character) => character is ' ' or '\t' or '\f';

    private static bool IsSeparator(char character) => IsPropertyWhitespace(character) || character is '=' or ':';

    public byte[] ToBytes(string? comment = null)
    {
        using var memory = new MemoryStream();
        Save(memory, comment);
        return memory.ToArray();
    }

    public string ToText(string? comment = null) => new UTF8Encoding(false).GetString(ToBytes(comment));

    public void Save(string path, string? comment = null, bool utf8 = false)
    {
        var temporary = path + ".tmp";
        var bytes = utf8
            ? new UTF8Encoding(false).GetBytes(ToText(comment))
            : ToBytes(comment);
        File.WriteAllBytes(temporary, bytes);
        try
        {
            File.Move(temporary, path, overwrite: true);
        }
        catch (IOException)
        {
            File.Copy(temporary, path, overwrite: true);
            File.Delete(temporary);
        }
    }

    public void Save(Stream stream, string? comment = null)
    {
        using var writer = new StreamWriter(stream, Encoding.Latin1, 1024, leaveOpen: true)
        {
            NewLine = "\n",
        };
        if (!string.IsNullOrEmpty(comment))
        {
            writer.WriteLine("#" + comment);
        }

        var now = DateTimeOffset.Now;
        writer.WriteLine("#" + now.ToString("ddd MMM dd HH:mm:ss ", CultureInfo.InvariantCulture)
            + now.ToString("zzz", CultureInfo.InvariantCulture).Replace(":", string.Empty)
            + " " + now.Year.ToString(CultureInfo.InvariantCulture));
        foreach (var pair in _values)
        {
            writer.Write(Escape(pair.Key, isKey: true));
            writer.Write('=');
            writer.Write(Escape(pair.Value, isKey: false));
            writer.Write('\n');
        }

        writer.Flush();
    }

    private static string Escape(string value, bool isKey)
    {
        var builder = new StringBuilder(value.Length + 8);
        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            switch (character)
            {
                case '\\': builder.Append("\\\\"); break;
                case '\t': builder.Append("\\t"); break;
                case '\n': builder.Append("\\n"); break;
                case '\r': builder.Append("\\r"); break;
                case '\f': builder.Append("\\f"); break;
                case ' ' when isKey || index == 0: builder.Append("\\ "); break;
                case '=' or ':' or '#' or '!':
                    builder.Append('\\').Append(character);
                    break;
                default:
                    if (character < 0x20 || character > 0x7E)
                    {
                        builder.Append("\\u").Append(((int)character).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        builder.Append(character);
                    }

                    break;
            }
        }

        return builder.ToString();
    }
}
