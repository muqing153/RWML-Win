using System.Text;

namespace Rwml.Win.Core.Versions;

/// <summary>One entry of <c>dependsOn</c>: an extension ID plus an optional version range.</summary>
public sealed class ExtensionRequirement
{
    public ExtensionRequirement(string id, VersionConstraint? constraint = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("A dependency needs an id", nameof(id));
        }

        Id = id;
        Constraint = constraint ?? VersionConstraint.Any;
    }

    public string Id { get; }

    public VersionConstraint Constraint { get; }

    public bool IsUnconstrained => ReferenceEquals(Constraint, VersionConstraint.Any);

    public static ExtensionRequirement? Parse(string? token)
    {
        if (token is null)
        {
            return null;
        }

        var text = token.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        var split = -1;
        for (var index = 0; index < text.Length; index++)
        {
            if (VersionConstraint.IsOperatorStart(text[index]))
            {
                split = index;
                break;
            }
        }

        if (split < 0)
        {
            return new ExtensionRequirement(text);
        }

        var id = text[..split].Trim();
        if (id.Length == 0)
        {
            return null;
        }

        return new ExtensionRequirement(id, VersionConstraint.Parse(text[split..]));
    }

    /// <summary>Splits a raw <c>dependsOn</c> value into requirement tokens.</summary>
    public static List<string> Tokenize(string? raw)
    {
        var tokens = new List<string>();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return tokens;
        }

        var index = 0;
        var length = raw.Length;
        while (index < length)
        {
            var character = raw[index];
            if (IsSeparator(character))
            {
                index++;
                continue;
            }

            var start = index;
            while (index < length && !IsSeparator(raw[index]) && !VersionConstraint.IsOperatorStart(raw[index]))
            {
                index++;
            }

            if (index == start)
            {
                index++;
                continue;
            }

            while (index < length)
            {
                var checkpoint = index;
                while (index < length && char.IsWhiteSpace(raw[index]))
                {
                    index++;
                }

                if (index >= length)
                {
                    break;
                }

                var next = raw[index];
                if (next is ',' or ';')
                {
                    break;
                }

                if (!VersionConstraint.IsOperatorStart(next))
                {
                    index = checkpoint;
                    break;
                }

                while (index < length && IsOperatorCharacter(raw[index]))
                {
                    index++;
                }

                while (index < length && char.IsWhiteSpace(raw[index]))
                {
                    index++;
                }

                if (index < length && raw[index] is '[' or '(')
                {
                    index++;
                    while (index < length && raw[index] != ']' && raw[index] != ')')
                    {
                        index++;
                    }

                    if (index < length)
                    {
                        index++;
                    }
                }
                else
                {
                    while (index < length && IsVersionCharacter(raw[index]))
                    {
                        index++;
                    }
                }
            }

            tokens.Add(Compact(raw[start..index]));
        }

        return tokens;
    }

    public bool SatisfiedBy(string? version) => Constraint.Matches(version);

    public string Text() => IsUnconstrained ? Id : Id + Constraint.Text;

    public override string ToString() => Text();

    private static string Compact(string token)
    {
        var result = new StringBuilder(token.Length);
        var sawConstraint = false;
        var pendingSpace = false;
        foreach (var character in token)
        {
            if (char.IsWhiteSpace(character))
            {
                pendingSpace = true;
                continue;
            }

            var constraintStart = IsConstraintStart(character);
            if (constraintStart && sawConstraint && pendingSpace)
            {
                result.Append(' ');
            }

            result.Append(character);
            if (constraintStart)
            {
                sawConstraint = true;
            }

            pendingSpace = false;
        }

        return result.ToString();
    }

    private static bool IsConstraintStart(char character) =>
        VersionConstraint.IsOperatorStart(character);

    private static bool IsSeparator(char character) =>
        char.IsWhiteSpace(character) || character is ',' or ';';

    private static bool IsOperatorCharacter(char character) =>
        character is '<' or '>' or '=' or '^' or '~' or '!';

    private static bool IsVersionCharacter(char character) =>
        char.IsLetterOrDigit(character) || character is '.' or '-' or '_' or '+' or '*';
}
