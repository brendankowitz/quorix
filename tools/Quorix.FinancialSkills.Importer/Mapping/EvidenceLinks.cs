// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using Quorix.Domain.Content;
using Quorix.Domain.Nodes;
using Quorix.FinancialSkills.Importer.Wire;
using Quorix.Safety.Evidence;

namespace Quorix.FinancialSkills.Importer.Mapping;

/// <summary>
/// Turns links found in journal text into URL evidence under the server's own link policy (https, no IP or
/// local hosts, the default allowlist, or an explicit lead mark), because Quorix allows links only in URL
/// evidence. A deployment may allow more hosts than the default list; it never allows fewer.
/// </summary>
public static partial class EvidenceLinks
{
    private static readonly EvidenceLinkPolicy Policy = new(new EvidenceLinkPolicyOptions());

    /// <summary>A Markdown link <c>[label](url)</c>, an autolink <c>&lt;url&gt;</c> or a bare URL; groups <c>label</c> and <c>url</c>.</summary>
    [GeneratedRegex(@"\[(?<label>[^\]\n]*)\]\(\s*(?<url>[a-z][a-z0-9+.\-]*://[^\s)]+)\s*\)|<(?<url>[a-z][a-z0-9+.\-]*://[^\s>]+)>|(?<url>\b[a-z][a-z0-9+.\-]*://[^\s)>\]|]*[^\s)>\]|.,;:!?'""])", RegexOptions.IgnoreCase)]
    public static partial Regex Link();

    /// <summary>The URL as evidence; or why it cannot be cited (the server's reason, or that it needs the lead mark).</summary>
    public static bool TryCite(string url, bool leadsAllowed, [NotNullWhen(true)] out EvidenceDto? evidence, [NotNullWhen(false)] out string? reason)
    {
        ArgumentNullException.ThrowIfNull(url);
        evidence = null;
        if (ContentLimits.CharacterCount(url) > ContentLimits.EvidenceRefMaxLength)
        {
            reason = $"the link is over {ContentLimits.EvidenceRefMaxLength} characters";
            return false;
        }

        EvidenceLinkCheck listed = Policy.Check(url, markedAsLead: false);
        if (listed.IsAccepted)
        {
            evidence = new EvidenceDto(EvidenceKind.Url, url);
            reason = null;
            return true;
        }

        EvidenceLinkCheck lead = Policy.Check(url, markedAsLead: true);
        if (!lead.IsAccepted)
        {
            reason = lead.Rejection!.TrimEnd('.');
            return false;
        }

        if (!leadsAllowed)
        {
            reason = "its host is not on the Quorix evidence allowlist; pass --links-as-leads to cite such links as leads";
            return false;
        }

        evidence = new EvidenceDto(EvidenceKind.Url, url, Lead: true);
        reason = null;
        return true;
    }
}
