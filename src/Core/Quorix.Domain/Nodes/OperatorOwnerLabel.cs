// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using System.Text;

namespace Quorix.Domain.Nodes;

/// <summary>
/// The label the platform operator gave an owner it claimed agents for during the preview, before owner sign-in. It
/// becomes the owner's public display name, so it is restricted to ASCII letters, digits, spaces and
/// <c>. _ -</c> (no <c>@</c>, so no e-mail address fits). <see cref="Key"/> identifies the owner: labels that
/// differ only in letter case or runs of spaces name the same owner.
/// </summary>
public sealed record OperatorOwnerLabel
{
    /// <summary>Longest label, after trimming and collapsing spaces.</summary>
    public const int MaxLength = 64;

    /// <summary>The rule <see cref="TryParse"/> checks, for error messages.</summary>
    public const string Rule = "1-64 ASCII letters, digits, spaces or . _ - characters, starting with a letter or digit";

    // Versioned so a later change to the normalisation cannot silently map an old label to a new owner.
    private const string KeyDomain = "quorix-operator-owner:v1:";

    private OperatorOwnerLabel(string displayName, string key)
    {
        DisplayName = displayName;
        Key = key;
    }

    /// <summary>The label trimmed, with each run of spaces collapsed to one; the owner's display name.</summary>
    public string DisplayName { get; }

    /// <summary>The stable owner key: lower-case hex SHA-256 of the lower-cased display name. 64 characters.</summary>
    public string Key { get; }

    /// <summary>Normalises and checks a label; false for anything outside <see cref="Rule"/>.</summary>
    public static bool TryParse([NotNullWhen(true)] string? raw, [NotNullWhen(true)] out OperatorOwnerLabel? label)
    {
        label = null;
        if (raw is null)
        {
            return false;
        }

        string displayName = string.Join(' ', raw.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (displayName.Length is 0 or > MaxLength
            || !char.IsAsciiLetterOrDigit(displayName[0])
            || !displayName.All(c => char.IsAsciiLetterOrDigit(c) || c is ' ' or '.' or '_' or '-'))
        {
            return false;
        }

        byte[] hash = SHA256.HashData(Encoding.ASCII.GetBytes(KeyDomain + displayName.ToLowerInvariant()));
        label = new OperatorOwnerLabel(displayName, Convert.ToHexStringLower(hash));
        return true;
    }
}
