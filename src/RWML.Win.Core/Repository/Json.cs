using System.Globalization;
using System.Text;

namespace Rwml.Win.Core.Repository;

/// <summary>
/// Strict JSON reader used for repository documents. The core does not depend on a JSON
/// package: this mirrors RWML's reader so malformed documents are rejected rather than
/// partially accepted.
/// </summary>
public sealed class Json
{
    private const int MaxDepth = 64;

    private readonly string _text;
    private int _index;

    private Json(string text)
    {
        _text = text;
    }

    public static object? Parse(string? text)
    {
        if (text is null)
        {
            throw new ArgumentException("JSON text is null");
        }

        var reader = new Json(text);
        reader.SkipWhitespace();
        var value = reader.Value(0);
        reader.SkipWhitespace();
        if (reader._index != text.Length)
        {
            throw reader.Error("trailing content");
        }

        return value;
    }

    public static Dictionary<string, object?> Object(object? value)
    {
        if (value is Dictionary<string, object?> map)
        {
            return new Dictionary<string, object?>(map, StringComparer.Ordinal);
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal);
    }

    public static List<object?> Array(object? value) =>
        value is List<object?> list ? new List<object?>(list) : new List<object?>();

    public static string String(object? value, string fallback) =>
        value is string text ? text : fallback;

    public static long Integer(object? value, long fallback)
    {
        switch (value)
        {
            case long number:
                return number;
            case int number:
                return number;
            case double number:
                return (long)number;
            case string text when long.TryParse(text.Trim(), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out var parsed):
                return parsed;
            default:
                return fallback;
        }
    }

    public static List<string> Strings(object? value)
    {
        var result = new List<string>();
        foreach (var element in Array(value))
        {
            if (element is string text && !string.IsNullOrWhiteSpace(text))
            {
                result.Add(text.Trim());
            }
        }

        return result;
    }

    private object? Value(int depth)
    {
        if (depth > MaxDepth)
        {
            throw Error("nesting is too deep");
        }

        if (_index >= _text.Length)
        {
            throw Error("unexpected end of input");
        }

        return _text[_index] switch
        {
            '{' => ObjectValue(depth),
            '[' => ArrayValue(depth),
            '"' => StringValue(),
            't' => Literal("true", true),
            'f' => Literal("false", false),
            'n' => Literal("null", null),
            _ => NumberValue(),
        };
    }

    private Dictionary<string, object?> ObjectValue(int depth)
    {
        _index++;
        var result = new Dictionary<string, object?>(StringComparer.Ordinal);
        SkipWhitespace();
        if (Peek() == '}')
        {
            _index++;
            return result;
        }

        while (true)
        {
            SkipWhitespace();
            if (Peek() != '"')
            {
                throw Error("object key must be a string");
            }

            var key = StringValue();
            SkipWhitespace();
            Expect(':');
            SkipWhitespace();
            result[key] = Value(depth + 1);
            SkipWhitespace();
            var separator = Next();
            if (separator == '}')
            {
                return result;
            }

            if (separator != ',')
            {
                throw Error("expected ',' or '}'");
            }
        }
    }

    private List<object?> ArrayValue(int depth)
    {
        _index++;
        var result = new List<object?>();
        SkipWhitespace();
        if (Peek() == ']')
        {
            _index++;
            return result;
        }

        while (true)
        {
            SkipWhitespace();
            result.Add(Value(depth + 1));
            SkipWhitespace();
            var separator = Next();
            if (separator == ']')
            {
                return result;
            }

            if (separator != ',')
            {
                throw Error("expected ',' or ']'");
            }
        }
    }

    private string StringValue()
    {
        Expect('"');
        var builder = new StringBuilder();
        while (true)
        {
            if (_index >= _text.Length)
            {
                throw Error("unterminated string");
            }

            var character = _text[_index++];
            if (character == '"')
            {
                return builder.ToString();
            }

            if (character != '\\')
            {
                if (character < 0x20)
                {
                    throw Error("control character in string");
                }

                builder.Append(character);
                continue;
            }

            if (_index >= _text.Length)
            {
                throw Error("unterminated escape");
            }

            var escape = _text[_index++];
            switch (escape)
            {
                case '"':
                    builder.Append('"');
                    break;
                case '\\':
                    builder.Append('\\');
                    break;
                case '/':
                    builder.Append('/');
                    break;
                case 'b':
                    builder.Append('\b');
                    break;
                case 'f':
                    builder.Append('\f');
                    break;
                case 'n':
                    builder.Append('\n');
                    break;
                case 'r':
                    builder.Append('\r');
                    break;
                case 't':
                    builder.Append('\t');
                    break;
                case 'u':
                    builder.Append(Unicode());
                    break;
                default:
                    throw Error("unknown escape \\" + escape);
            }
        }
    }

    private char Unicode()
    {
        if (_index + 4 > _text.Length)
        {
            throw Error("truncated unicode escape");
        }

        var digits = _text.Substring(_index, 4);
        if (!ushort.TryParse(digits, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var value))
        {
            throw Error("invalid unicode escape \\u" + digits);
        }

        _index += 4;
        return (char)value;
    }

    private object NumberValue()
    {
        var start = _index;
        if (Peek() == '-')
        {
            _index++;
        }

        while (_index < _text.Length && char.IsDigit(_text[_index]))
        {
            _index++;
        }

        var fractional = false;
        if (_index < _text.Length && _text[_index] == '.')
        {
            fractional = true;
            _index++;
            while (_index < _text.Length && char.IsDigit(_text[_index]))
            {
                _index++;
            }
        }

        if (_index < _text.Length && (_text[_index] == 'e' || _text[_index] == 'E'))
        {
            fractional = true;
            _index++;
            if (_index < _text.Length && (_text[_index] == '+' || _text[_index] == '-'))
            {
                _index++;
            }

            while (_index < _text.Length && char.IsDigit(_text[_index]))
            {
                _index++;
            }
        }

        var literal = _text[start.._index];
        if (literal.Length == 0 || literal == "-")
        {
            throw Error("expected a value");
        }

        if (!fractional)
        {
            if (long.TryParse(literal, NumberStyles.Integer, CultureInfo.InvariantCulture, out var integer))
            {
                return integer;
            }

            throw Error("invalid number " + literal);
        }

        if (double.TryParse(literal, NumberStyles.Float, CultureInfo.InvariantCulture, out var real))
        {
            return real;
        }

        throw Error("invalid number " + literal);
    }

    private object? Literal(string literal, object? value)
    {
        if (!_text.AsSpan(_index).StartsWith(literal, StringComparison.Ordinal))
        {
            throw Error("expected " + literal);
        }

        _index += literal.Length;
        return value;
    }

    private void SkipWhitespace()
    {
        while (_index < _text.Length)
        {
            var character = _text[_index];
            if (character is ' ' or '\t' or '\n' or '\r')
            {
                _index++;
            }
            else
            {
                return;
            }
        }
    }

    private char Peek()
    {
        if (_index >= _text.Length)
        {
            throw Error("unexpected end of input");
        }

        return _text[_index];
    }

    private char Next()
    {
        var character = Peek();
        _index++;
        return character;
    }

    private void Expect(char expected)
    {
        if (Peek() != expected)
        {
            throw Error("expected '" + expected + "'");
        }

        _index++;
    }

    private ArgumentException Error(string message)
    {
        var line = 1;
        var column = 1;
        for (var position = 0; position < Math.Min(_index, _text.Length); position++)
        {
            if (_text[position] == '\n')
            {
                line++;
                column = 1;
            }
            else
            {
                column++;
            }
        }

        return new ArgumentException("Invalid JSON at line " + line + ", column " + column + ": " + message);
    }
}
