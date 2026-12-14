using System.Globalization;
using System.Text;

namespace Rwml.Win.Core.Versions;

/// <summary>
/// A range an installed extension version must satisfy. Ported from RWML's
/// <c>VersionConstraint</c>; unparsable text yields a constraint that never matches
/// instead of an exception, so one author's typo cannot stop other extensions loading.
/// </summary>
public sealed class VersionConstraint
{
    private static readonly string[] Operators = { ">=", "<=", "==", ">", "<", "=", "^", "~" };

    private readonly List<Bound> _lower;
    private readonly List<Bound> _upper;

    private VersionConstraint(string text, List<Bound> lower, List<Bound> upper, bool invalid)
    {
        Text = text;
        _lower = lower;
        _upper = upper;
        Invalid = invalid;
    }

    public static VersionConstraint Any { get; } = new("*", new List<Bound>(), new List<Bound>(), false);

    public string Text { get; }

    public bool Invalid { get; }

    public static VersionConstraint InvalidConstraint(string? text) =>
        new(text?.Trim() ?? string.Empty, new List<Bound>(), new List<Bound>(), true);

    public static VersionConstraint Parse(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        if (text.Length == 0 || text == "*" || text.Equals("x", StringComparison.OrdinalIgnoreCase))
        {
            return Any;
        }

        try
        {
            return text[0] is '[' or '(' ? ParseRange(text) : ParseBounds(text);
        }
        catch (Exception)
        {
            return InvalidConstraint(text);
        }
    }

    /// <summary>Lowest accepted version, or <c>null</c> when unbounded.</summary>
    public string? Lowest()
    {
        Bound? bound = null;
        foreach (var candidate in _lower)
        {
            if (bound is null || candidate.Version.CompareTo(bound.Version) > 0)
            {
                bound = candidate;
            }
        }

        return bound?.Version.Text;
    }

    public bool Matches(string? version)
    {
        if (Invalid)
        {
            return false;
        }

        var candidate = ExtensionVersion.Parse(version);
        foreach (var bound in _lower)
        {
            if (!bound.AllowsAsLower(candidate))
            {
                return false;
            }
        }

        foreach (var bound in _upper)
        {
            if (!bound.AllowsAsUpper(candidate))
            {
                return false;
            }
        }

        return true;
    }

    public override string ToString() => Text;

    internal static bool IsOperatorStart(char character) =>
        character is '<' or '>' or '=' or '^' or '~' or '[' or '(';

    private static VersionConstraint ParseBounds(string text)
    {
        var lower = new List<Bound>();
        var upper = new List<Bound>();
        var index = 0;
        var parsed = false;
        while (index < text.Length)
        {
            var character = text[index];
            if (IsSeparator(character))
            {
                index++;
                continue;
            }

            var op = string.Empty;
            foreach (var candidate in Operators)
            {
                if (text.AsSpan(index).StartsWith(candidate, StringComparison.Ordinal))
                {
                    op = candidate;
                    index += candidate.Length;
                    break;
                }
            }

            while (index < text.Length && char.IsWhiteSpace(text[index]))
            {
                index++;
            }

            var start = index;
            while (index < text.Length && !IsSeparator(text[index]) && !IsOperatorStart(text[index]))
            {
                index++;
            }

            var version = text[start..index].Trim();
            if (version.Length == 0)
            {
                throw new FormatException(text);
            }

            Add(lower, upper, op, version);
            parsed = true;
        }

        if (!parsed)
        {
            throw new FormatException(text);
        }

        return new VersionConstraint(text, lower, upper, false);
    }

    private static VersionConstraint ParseRange(string text)
    {
        var lower = new List<Bound>();
        var upper = new List<Bound>();
        var open = text[0];
        var close = text[^1];
        if ((close != ')' && close != ']') || text.Length < 2)
        {
            throw new FormatException(text);
        }

        var content = text[1..^1];
        var parts = content.Split(',');
        if (parts.Length == 1)
        {
            var exact = parts[0].Trim();
            if (exact.Length == 0)
            {
                return Any;
            }

            Add(lower, upper, "=", exact);
            return new VersionConstraint(text, lower, upper, false);
        }

        if (parts.Length != 2)
        {
            throw new FormatException(text);
        }

        var minimum = parts[0].Trim();
        var maximum = parts[1].Trim();
        if (minimum.Length > 0)
        {
            lower.Add(new Bound(ExtensionVersion.Parse(minimum), open == '['));
        }

        if (maximum.Length > 0)
        {
            upper.Add(new Bound(ExtensionVersion.Parse(maximum), close == ']'));
        }

        return new VersionConstraint(text, lower, upper, false);
    }

    private static void Add(List<Bound> lower, List<Bound> upper, string op, string version)
    {
        switch (op)
        {
            case ">=":
                lower.Add(new Bound(ExtensionVersion.Parse(version), true));
                return;
            case ">":
                lower.Add(new Bound(ExtensionVersion.Parse(version), false));
                return;
            case "<=":
                upper.Add(new Bound(ExtensionVersion.Parse(version), true));
                return;
            case "<":
                upper.Add(new Bound(ExtensionVersion.Parse(version), false));
                return;
            case "^":
                lower.Add(new Bound(ExtensionVersion.Parse(version), true));
                upper.Add(new Bound(ExtensionVersion.Parse(CompatibleCeiling(version)), false));
                return;
            case "~":
                lower.Add(new Bound(ExtensionVersion.Parse(version), true));
                upper.Add(new Bound(ExtensionVersion.Parse(NextMinor(version)), false));
                return;
            default:
                if (HasWildcard(version))
                {
                    var prefix = NumericPrefix(version);
                    lower.Add(new Bound(ExtensionVersion.Parse(prefix), true));
                    upper.Add(new Bound(ExtensionVersion.Parse(IncrementLast(prefix)), false));
                }
                else
                {
                    var exact = ExtensionVersion.Parse(version);
                    lower.Add(new Bound(exact, true));
                    upper.Add(new Bound(exact, true));
                }

                return;
        }
    }

    private static string CompatibleCeiling(string version)
    {
        var numbers = ExtensionVersion.Parse(version).Numbers;
        var target = numbers.Count - 1;
        for (var index = 0; index < numbers.Count; index++)
        {
            if (numbers[index] != 0)
            {
                target = index;
                break;
            }
        }

        var result = new StringBuilder();
        for (var index = 0; index <= target; index++)
        {
            if (index > 0)
            {
                result.Append('.');
            }

            result.Append(index == target
                ? numbers[index] + 1
                : numbers[index]);
        }

        return result.ToString();
    }

    private static string NextMinor(string version)
    {
        var numbers = ExtensionVersion.Parse(version).Numbers;
        if (numbers.Count == 1)
        {
            return (numbers[0] + 1).ToString(CultureInfo.InvariantCulture);
        }

        return numbers[0].ToString(CultureInfo.InvariantCulture)
            + "." + (numbers[1] + 1).ToString(CultureInfo.InvariantCulture);
    }

    private static bool HasWildcard(string version)
    {
        foreach (var part in version.Split('.'))
        {
            var lower = part.Trim().ToLowerInvariant();
            if (lower is "*" or "x")
            {
                return true;
            }
        }

        return false;
    }

    private static string NumericPrefix(string version)
    {
        var result = new StringBuilder();
        foreach (var part in version.Split('.'))
        {
            var lower = part.Trim().ToLowerInvariant();
            if (lower is "*" or "x")
            {
                break;
            }

            if (result.Length > 0)
            {
                result.Append('.');
            }

            result.Append(part.Trim());
        }

        return result.Length == 0 ? "0" : result.ToString();
    }

    internal static string IncrementLast(string version)
    {
        var numbers = ExtensionVersion.Parse(version).Numbers.ToList();
        numbers[^1]++;
        return string.Join(".", numbers.Select(value => value.ToString(CultureInfo.InvariantCulture)));
    }

    private static bool IsSeparator(char character) =>
        char.IsWhiteSpace(character) || character is ',' or ';';

    private sealed class Bound
    {
        public Bound(ExtensionVersion version, bool inclusive)
        {
            Version = version;
            Inclusive = inclusive;
        }

        public ExtensionVersion Version { get; }

        public bool Inclusive { get; }

        public bool AllowsAsLower(ExtensionVersion candidate)
        {
            var comparison = candidate.CompareTo(Version);
            return comparison > 0 || (comparison == 0 && Inclusive);
        }

        public bool AllowsAsUpper(ExtensionVersion candidate)
        {
            var comparison = candidate.CompareTo(Version);
            return comparison < 0 || (comparison == 0 && Inclusive);
        }
    }
}
