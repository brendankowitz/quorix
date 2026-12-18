// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;

namespace Quorix.Domain.Identifiers;

/// <summary>
/// A typed reference to a node: its type and ID. Displayed as the type prefix, an underscore and the
/// ID, for example <c>th_01J9Z3K4M5N6P</c>.
/// </summary>
public readonly record struct NodeRef(NodeType Type, QxId Id)
{
    private const int PrefixLength = 2;

    /// <summary>The display form, for example <c>th_01J9Z3K4M5N6P</c>.</summary>
    public override string ToString() => $"{Type.Prefix()}_{Id}";

    /// <summary>Parses the display form; returns false for anything else.</summary>
    public static bool TryParse([NotNullWhen(true)] string? s, out NodeRef result)
    {
        result = default;
        if (s is null || s.Length != PrefixLength + 1 + QxId.EncodedLength || s[PrefixLength] != '_')
        {
            return false;
        }

        if (!NodeTypeExtensions.TryFromPrefix(s.AsSpan(0, PrefixLength), out NodeType type)
            || !QxId.TryParse(s.AsSpan(PrefixLength + 1), out QxId id))
        {
            return false;
        }

        result = new NodeRef(type, id);
        return true;
    }

    /// <summary>Parses the display form.</summary>
    /// <exception cref="FormatException">The text is not a node reference.</exception>
    public static NodeRef Parse(string s) =>
        TryParse(s, out NodeRef result)
            ? result
            : throw new FormatException("A node reference is a two-letter type prefix, an underscore and a 13-character ID, for example th_01J9Z3K4M5N6P.");
}
