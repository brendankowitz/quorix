// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Content;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>A typed evidence reference. Immutable once published.</summary>
/// <param name="Id">Evidence ID.</param>
/// <param name="Kind">What <paramref name="Ref"/> points at.</param>
/// <param name="Ref">The reference: a filing key, metric name, https URL, dataset hash or node reference.</param>
/// <param name="Note">Optional short note on why it matters.</param>
public sealed record Evidence(QxId Id, EvidenceKind Kind, string Ref, string? Note)
{
    /// <summary>Checks lengths and the shape of <see cref="Ref"/> for its kind.</summary>
    public IReadOnlyList<ValidationError> Validate()
    {
        Validator v = new();
        v.Defined(Kind, "kind");
        v.Text(Ref, "ref", ContentLimits.EvidenceRefMaxLength);
        v.Text(Note, "note", ContentLimits.EvidenceNoteMaxLength, required: false);
        if (Kind == EvidenceKind.Url)
        {
            v.Require(
                Uri.TryCreate(Ref, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps,
                "ref",
                "Set ref to an absolute https URL for url evidence.");
        }
        else if (Kind == EvidenceKind.Node)
        {
            v.Require(NodeRef.TryParse(Ref, out _), "ref", "Set ref to a node reference such as th_01J9Z3K4M5N6P for node evidence.");
        }

        return v.Errors;
    }
}
