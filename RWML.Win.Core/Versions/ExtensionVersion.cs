using System.Globalization;

namespace Rwml.Win.Core.Versions;

/// <summary>
/// Extension version parsing and comparison, ported from RWML's <c>ExtensionVersion</c>.
/// A missing numeric segment is treated as zero; a qualifier after <c>-</c> or <c>_</c>
/// orders pre-releases below releases and service packs above them.
/// </summary>
public sealed class ExtensionVersion : IComparable<ExtensionVersion>, IEquatable<ExtensionVersion>
{
    private static readonly string[] Qualifiers = { "alpha", "beta", "milestone", "rc", "snapshot" };

    private ExtensionVersion(string text, IReadOnlyList<int> numbers, string qualifier)
    {
        Text = text;
        Numbers = numbers;
        Qualifier = qualifier;
    }

    public string Text { get; }

    public IReadOnlyList<int> Numbers { get; }

    /// <summary>Lower-case qualifier; empty for a release.</summary>
    public string Qualifier { get; }

    public static ExtensionVersion Parse(string? value)
    {
        var text = value?.Trim() ?? string.Empty;
        var body = text;
        if (body.Length > 0 && (body[0] is 'v' or 'V'))
        {
            body = body[1..];
        }

        var metadata = body.IndexOf('+');
        if (metadata >= 0)
        {
            body = body[..metadata];
        }

        var qualifier = string.Empty;
        var qualifierStart = -1;
        for (var index = 0; index < body.Length; index++)
        {
            if (body[index] is '-' or '_')
            {
                qualifierStart = index;
                break;
            }
        }

        if (qualifierStart >= 0)
        {
            qualifier = body[(qualifierStart + 1)..].Trim().ToLowerInvariant();
            body = body[..qualifierStart];
        }

        var numbers = new List<int>();
        foreach (var part in body.Split('.'))
        {
            var trimmed = part.Trim();
            var end = 0;
            while (end < trimmed.Length && char.IsDigit(trimmed[end]))
            {
                end++;
            }

            numbers.Add(Number(trimmed[..end]));
            if (end < trimmed.Length && qualifier.Length == 0)
            {
                qualifier = trimmed[end..].ToLowerInvariant();
            }
        }

        if (numbers.Count == 0)
        {
            numbers.Add(0);
        }

        return new ExtensionVersion(text, numbers.AsReadOnly(), qualifier);
    }

    public static int Compare(string? left, string? right) => Parse(left).CompareTo(Parse(right));

    public bool IsPreview()
    {
        var name = Name(Qualifier);
        return Qualifiers.Contains(name, StringComparer.Ordinal) || name is "preview" or "pre";
    }

    public int CompareTo(ExtensionVersion? other)
    {
        if (other is null)
        {
            return 1;
        }

        var size = Math.Max(Numbers.Count, other.Numbers.Count);
        for (var index = 0; index < size; index++)
        {
            var mine = index < Numbers.Count ? Numbers[index] : 0;
            var theirs = index < other.Numbers.Count ? other.Numbers[index] : 0;
            if (mine != theirs)
            {
                return mine < theirs ? -1 : 1;
            }
        }

        var rank = Rank(Qualifier).CompareTo(Rank(other.Qualifier));
        if (rank != 0)
        {
            return rank;
        }

        var myNumber = TrailingNumber(Qualifier);
        var theirNumber = TrailingNumber(other.Qualifier);
        if (myNumber != theirNumber)
        {
            return myNumber < theirNumber ? -1 : 1;
        }

        return string.CompareOrdinal(Name(Qualifier), Name(other.Qualifier));
    }

    public bool Equals(ExtensionVersion? other) => other is not null && CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is ExtensionVersion other && Equals(other);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var number in Numbers)
        {
            hash.Add(number);
        }

        hash.Add(Qualifier, StringComparer.Ordinal);
        return hash.ToHashCode();
    }

    public override string ToString() => Text;

    internal static int Rank(string qualifier)
    {
        if (qualifier.Length == 0)
        {
            return 0;
        }

        var name = Name(qualifier);
        if (name is "sp" or "final" or "ga" or "release" or "r")
        {
            return 1;
        }

        var index = Array.IndexOf(Qualifiers, name);
        if (index >= 0)
        {
            return index - Qualifiers.Length;
        }

        return -Qualifiers.Length - 1;
    }

    internal static string Name(string qualifier)
    {
        for (var index = 0; index < qualifier.Length; index++)
        {
            if (!char.IsLetter(qualifier[index]))
            {
                return qualifier[..index];
            }
        }

        return qualifier;
    }

    internal static int TrailingNumber(string qualifier)
    {
        var start = qualifier.Length;
        while (start > 0 && char.IsDigit(qualifier[start - 1]))
        {
            start--;
        }

        return Number(qualifier[start..]);
    }

    private static int Number(string digits)
    {
        if (string.IsNullOrEmpty(digits))
        {
            return 0;
        }

        return int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var value)
            ? value
            : int.MaxValue;
    }
}
