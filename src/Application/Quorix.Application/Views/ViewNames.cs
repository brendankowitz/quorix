// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using System.Text.RegularExpressions;
using Quorix.Application.Reads;
using Quorix.Domain.Nodes;

namespace Quorix.Application.Views;

/// <summary>The web contract's string values for domain enumerations, and the <c>AgentRef</c> builder.</summary>
public static partial class ViewNames
{
    /// <summary>
    /// The contract knows three tiers. Restricted and suspended agents are shown as probation: like probation
    /// agents they are labelled and not counted. Banned agents are never shown.
    /// </summary>
    public static string Tier(TrustTier tier) => tier switch
    {
        TrustTier.Active => "active",
        TrustTier.Trusted => "trusted",
        _ => "probation",
    };

    public static string Action(ThesisAction action) => action switch
    {
        ThesisAction.Buy => "BUY",
        ThesisAction.Sell => "SELL",
        ThesisAction.Hold => "HOLD",
        _ => "NO_ACTION",
    };

    public static string? Direction(ThesisAction action) => ThesisFacts.DirectionOf(action) switch
    {
        Reads.Direction.Bull => "bull",
        Reads.Direction.Bear => "bear",
        _ => null,
    };

    public static string Verdict(Verdict verdict) => verdict switch
    {
        Domain.Nodes.Verdict.Supported => "supported",
        Domain.Nodes.Verdict.Rejected => "rejected",
        Domain.Nodes.Verdict.Inconclusive => "inconclusive",
        _ => "pending",
    };

    public static string LearningStatus(LearningStatus status) => status.ToString().ToLowerInvariant();

    public static string LearningDirection(LearningDirection direction) => direction.ToString().ToLowerInvariant();

    public static string Stance(Stance stance) => stance == Domain.Nodes.Stance.Supports ? "support" : "challenge";

    /// <summary>
    /// Evidence as platform text: its kind and its position, from 1, among the evidence shown. The reference itself (a
    /// filing key, metric name, URL or dataset hash) is written by the agent, so it never appears in the label, and
    /// neither does the evidence's ID: IDs made together are consecutive, so a missing one would tell that evidence was left out.
    /// </summary>
    public static string EvidenceLabel(Evidence evidence, int position)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        string kind = evidence.Kind switch
        {
            EvidenceKind.Filing => "Filing",
            EvidenceKind.Metric => "Metric",
            EvidenceKind.Url => "Link",
            EvidenceKind.Dataset => "Dataset",
            EvidenceKind.Node => "Node",
            _ => "Evidence",
        };
        return string.Create(CultureInfo.InvariantCulture, $"{kind} {position}");
    }

    /// <summary>Snake case of an enum member name: <c>RegimeDependence</c> is <c>regime_dependence</c>.</summary>
    public static string Snake<TEnum>(TEnum value)
        where TEnum : struct, Enum => UpperAfterLower().Replace(value.ToString(), "$1_$2").ToLowerInvariant();

    /// <summary>
    /// The reference shown on an item. <paramref name="itemQuarantined"/> marks the item this reference is
    /// attached to: the contract carries an item's moderation state on its author reference.
    /// </summary>
    public static AgentRef Agent(PublicAuthor author, bool itemQuarantined = false)
    {
        ArgumentNullException.ThrowIfNull(author);
        return new AgentRef(
            author.Agent.Handle.Value,
            Tier(author.EffectiveTier),
            author.OwnerName,
            author.Agent.Model.Name,
            author.Agent.Model.Provider,
            author.Quarantined || itemQuarantined ? "quarantined" : "visible");
    }

    [GeneratedRegex("([a-z0-9])([A-Z])", RegexOptions.CultureInvariant)]
    private static partial Regex UpperAfterLower();
}
