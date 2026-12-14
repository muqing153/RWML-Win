// ============================================================
// 文件：RWML.Win.Core/Repository/Json.cs
// 职责：提供严格模式的 JSON 解析器与取值辅助方法，供仓储目录文档解析使用，
//       对畸形输入直接拒绝而非部分接受。
// ============================================================

using System.Globalization;
using System.Text;

namespace Rwml.Win.Core.Repository;

/// <summary>
/// 仓储目录文档使用的严格 JSON 读取器。核心层不依赖任何第三方 JSON 包：
/// 这里参照 RWML 的读取器实现，使畸形文档被直接拒绝，而不是被部分接受。
/// 本类型为一次性使用，每次解析都新建实例，解析完毕即可丢弃。
/// </summary>
public sealed class Json
{
    /// <summary>允许的最大嵌套深度，超过即视为畸形文档，防止深递归导致栈溢出。</summary>
    private const int MaxDepth = 64;

    /// <summary>当前实例正在解析的完整 JSON 文本。</summary>
    private readonly string _text;
    /// <summary>当前解析游标在 <see cref="_text"/> 中的位置。</summary>
    private int _index;

    /// <summary>以要解析的文本创建读取器实例，仅供 <see cref="Parse"/> 内部使用。</summary>
    private Json(string text)
    {
        _text = text;
    }

    /// <summary>
    /// 解析完整 JSON 文本：要求整段文本恰好构成一个值，任何尾随内容都会被判定为错误。
    /// </summary>
    /// <param name="text">待解析的 JSON 文本，不能为 null。</param>
    /// <returns>解析后的对象图，由 <see cref="Dictionary{TKey, TValue}"/>、<see cref="List{T}"/>、字符串、整数、浮点数、布尔值或 null 组成。</returns>
    /// <exception cref="ArgumentException">文本为 null 或语法非法时抛出，错误消息包含行列定位。</exception>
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
        // 顶层值之后必须立即结束，否则说明文档中存在多余的尾随内容。
        if (reader._index != text.Length)
        {
            throw reader.Error("trailing content");
        }

        return value;
    }

    /// <summary>把解析结果转为新的有序字典副本；若值不是对象则返回空字典。</summary>
    public static Dictionary<string, object?> Object(object? value)
    {
        if (value is Dictionary<string, object?> map)
        {
            return new Dictionary<string, object?>(map, StringComparer.Ordinal);
        }

        return new Dictionary<string, object?>(StringComparer.Ordinal);
    }

    /// <summary>把解析结果转为新的列表副本；若值不是数组则返回空列表。</summary>
    public static List<object?> Array(object? value) =>
        value is List<object?> list ? new List<object?>(list) : new List<object?>();

    /// <summary>取出字符串值；类型不匹配时返回 <paramref name="fallback"/>。</summary>
    public static string String(object? value, string fallback) =>
        value is string text ? text : fallback;

    /// <summary>把数字或数字字符串转换为 64 位整数，无法转换时返回 <paramref name="fallback"/>。</summary>
    /// <remarks>字符串按不变文化（InvariantCulture）解析，避免宿主区域设置影响结果。</remarks>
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

    /// <summary>把数组中的非空字符串去除首尾空白后收集为新列表。</summary>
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

    /// <summary>按当前首字符分派到对象、数组、字符串、字面量或数字的解析分支。</summary>
    /// <param name="depth">当前嵌套深度，用于限制递归层数。</param>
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

        // 以当前首字符区分值类型，未命中前几种的情况一律按数字解析。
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

    /// <summary>解析 JSON 对象：键必须是字符串，重复键以最后出现的值为准。</summary>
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

    /// <summary>解析 JSON 数组，元素按顺序递归解析。</summary>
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

    /// <summary>解析带转义的 JSON 字符串，拒绝未终止字符串以及未转义的控制字符。</summary>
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
                // RFC 8259 规定字符串内不得出现 U+0000 至 U+001F 的未转义控制字符。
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

    /// <summary>解析 <c>\uXXXX</c> 形式的四位十六进制转义。</summary>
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

    /// <summary>
    /// 解析整数或浮点数：不含小数点与指数时以 <see cref="long"/> 表示，否则以 <see cref="double"/> 表示。
    /// </summary>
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

        // 出现小数点或指数时标记为浮点数，后续改按 double 解析。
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

    /// <summary>匹配并消费 <paramref name="literal"/> 字面量（true/false/null），返回其对应值。</summary>
    private object? Literal(string literal, object? value)
    {
        if (!_text.AsSpan(_index).StartsWith(literal, StringComparison.Ordinal))
        {
            throw Error("expected " + literal);
        }

        _index += literal.Length;
        return value;
    }

    /// <summary>跳过 JSON 空白字符（空格、制表符、换行、回车）。</summary>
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

    /// <summary>查看当前字符但不移动游标；已到达文本末尾时报错。</summary>
    private char Peek()
    {
        if (_index >= _text.Length)
        {
            throw Error("unexpected end of input");
        }

        return _text[_index];
    }

    /// <summary>读取当前字符并前移一位游标。</summary>
    private char Next()
    {
        var character = Peek();
        _index++;
        return character;
    }

    /// <summary>断言当前字符为期望值并前移游标，否则抛出带定位的解析错误。</summary>
    private void Expect(char expected)
    {
        if (Peek() != expected)
        {
            throw Error("expected '" + expected + "'");
        }

        _index++;
    }

    /// <summary>根据当前游标位置计算行列号，构造带定位信息的解析异常。</summary>
    private ArgumentException Error(string message)
    {
        // 从文本开头扫描到当前游标，遇到换行即递增行号并重置列号。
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
