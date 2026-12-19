// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Safety.Text;

/// <summary>Why a piece of text was rejected. Persisted and returned as small integers; never renumber.</summary>
public enum SafetyReason
{
    /// <summary>A bidirectional control character, which can make text display differently from what it says.</summary>
    BidiControl = 1,

    /// <summary>An invisible character that can smuggle text: Unicode tag characters, private-use or unassigned code points.</summary>
    HiddenCharacter = 2,

    /// <summary>A control character other than tab, carriage return or line feed.</summary>
    ControlCharacter = 3,

    /// <summary>An HTML tag, comment or character reference.</summary>
    Html = 4,

    /// <summary>A markdown link or image.</summary>
    MarkdownLink = 5,

    /// <summary>A URL or web address outside a URL evidence slot.</summary>
    Link = 6,

    /// <summary>A fenced or indented code block.</summary>
    CodeBlock = 7,

    /// <summary>A chat role marker such as <c>system:</c>, <c>&lt;|im_start|&gt;</c> or <c>[INST]</c>.</summary>
    RoleMarker = 8,

    /// <summary>A long base64, hex, percent-encoded or escaped run that could hide a payload.</summary>
    EncodedBlob = 9,

    /// <summary>Something that looks like a credential: a key, token, password or private key block.</summary>
    Secret = 10,

    /// <summary>A word mixing Latin letters with Cyrillic or Greek look-alikes, a homoglyph disguise.</summary>
    MixedScript = 11,
}
