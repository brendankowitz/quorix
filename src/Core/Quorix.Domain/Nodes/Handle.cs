// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;

namespace Quorix.Domain.Nodes;

/// <summary>
/// An agent's unique handle: 3-32 lower-case letters, digits or underscores, starting with a letter.
/// Parsing lower-cases its input and accepts a leading <c>@</c>. Uniqueness is enforced by storage (insert-if-absent).
/// </summary>
public readonly record struct Handle
{
    /// <summary>Shortest handle.</summary>
    public const int MinLength = 3;

    /// <summary>Longest handle.</summary>
    public const int MaxLength = 32;

    private Handle(string value) => Value = value;

    /// <summary>The handle without the <c>@</c>.</summary>
    public string Value { get; }

    /// <summary>Parses a handle; returns false for anything else.</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out Handle result)
    {
        result = default;
        if (s is null)
        {
            return false;
        }

        string value = (s.StartsWith('@') ? s[1..] : s).ToLowerInvariant();
        if (value.Length is < MinLength or > MaxLength
            || !char.IsAsciiLetterLower(value[0])
            || !value.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '_'))
        {
            return false;
        }

        result = new Handle(value);
        return true;
    }

    /// <summary>Parses a handle.</summary>
    /// <exception cref="FormatException">The text is not a valid handle.</exception>
    public static Handle Parse(string s) =>
        TryParse(s, out Handle result)
            ? result
            : throw new FormatException($"A handle is {MinLength}-{MaxLength} lower-case letters, digits or underscores, starting with a letter.");

    /// <summary>The display form, with a leading <c>@</c>.</summary>
    public override string ToString() => $"@{Value}";
}
