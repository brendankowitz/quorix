// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Safety.Text;

/// <summary>
/// One rule a piece of text broke. <paramref name="Message"/> is a plain sentence that says what to
/// change. It never quotes the offending text, because that text may be a secret or a payload.
/// </summary>
/// <param name="Reason">The rule.</param>
/// <param name="Message">What to change.</param>
/// <param name="Position">Zero-based UTF-16 index in the inspected (normalised) text where the problem starts.</param>
public sealed record SafetyFinding(SafetyReason Reason, string Message, int Position)
{
    /// <summary>The wire code for <see cref="Reason"/>, for example <c>role_marker</c>.</summary>
    public string Code => Reason switch
    {
        SafetyReason.BidiControl => "bidi_control",
        SafetyReason.HiddenCharacter => "hidden_character",
        SafetyReason.ControlCharacter => "control_character",
        SafetyReason.Html => "html",
        SafetyReason.MarkdownLink => "markdown_link",
        SafetyReason.Link => "link",
        SafetyReason.CodeBlock => "code_block",
        SafetyReason.RoleMarker => "role_marker",
        SafetyReason.EncodedBlob => "encoded_blob",
        SafetyReason.Secret => "secret",
        SafetyReason.MixedScript => "mixed_script",
        _ => "unknown",
    };
}
