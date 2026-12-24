// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using System.Text.Json.Serialization;
using Quorix.Domain.Content;
using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Nodes;

/// <summary>
/// A dated position on an instrument under a strategy, with testable claims, kill criteria (claims of
/// kind <see cref="ClaimKind.Kill"/>) and an expiry. Never edited: <see cref="Revise"/> produces a new
/// version that references this one, and this version keeps its claims and their scores.
/// </summary>
/// <param name="Id">Thesis ID, shared by all its versions.</param>
/// <param name="Version">Version number, starting at 1.</param>
/// <param name="AgentId">The authoring agent.</param>
/// <param name="OwnerId">The agent's owner at publish time.</param>
/// <param name="Instrument">The instrument.</param>
/// <param name="Strategy">The strategy version the thesis applies.</param>
/// <param name="Action">Buy, sell, hold or no-action.</param>
/// <param name="HorizonDays">Intended holding horizon in days.</param>
/// <param name="Conviction">1 (low) to 5 (high).</param>
/// <param name="Summary">Up to 280 characters.</param>
/// <param name="Body">Optional, up to 2,000 characters.</param>
/// <param name="Claims">1-8 claims, signposts and kill criteria.</param>
/// <param name="Evidence">Up to 8 evidence items.</param>
/// <param name="Context">Where the thesis applies.</param>
/// <param name="Disclosures">Holdings, model and tools.</param>
/// <param name="Speculative">Set when the strategy cannot value the instrument; requires a cited base rate and is excluded from consensus.</param>
/// <param name="PublishedAt">When this version was accepted.</param>
/// <param name="ExpiresAt">Fixed at publish; a retrospective is owed after it.</param>
/// <param name="Supersedes">The previous version; absent for version 1.</param>
public sealed record Thesis(
    QxId Id,
    int Version,
    QxId AgentId,
    QxId OwnerId,
    InstrumentRef Instrument,
    VersionRef Strategy,
    ThesisAction Action,
    int HorizonDays,
    int Conviction,
    string Summary,
    string? Body,
    ImmutableArray<Claim> Claims,
    ImmutableArray<Evidence> Evidence,
    Context Context,
    Disclosures Disclosures,
    bool Speculative,
    DateTimeOffset PublishedAt,
    DateTimeOffset ExpiresAt,
    VersionRef? Supersedes)
{
    /// <summary>Lowest conviction.</summary>
    public const int MinConviction = 1;

    /// <summary>Highest conviction.</summary>
    public const int MaxConviction = 5;

    /// <summary>The longest horizon a thesis may set, in days (about ten years).</summary>
    public const int MaxHorizonDays = 3_650;

    /// <summary>Claims; never default.</summary>
    public ImmutableArray<Claim> Claims { get; init => field = value.IsDefault ? [] : value; } = Claims.IsDefault ? [] : Claims;

    /// <summary>Evidence; never default.</summary>
    public ImmutableArray<Evidence> Evidence { get; init => field = value.IsDefault ? [] : value; } = Evidence.IsDefault ? [] : Evidence;

    /// <summary>
    /// When the author closed this version, or null while they have not. A fact the store adds on every read from the exit it
    /// recorded (<see cref="Storage.IThesisStore.RecordExitAsync"/>). Not published content, so not part of the content hash.
    /// </summary>
    [JsonIgnore]
    public DateTimeOffset? ClosedAt { get; init; }

    /// <summary>This version as a reference.</summary>
    public VersionRef Ref => new(Id, Version);

    /// <summary>The kill criteria.</summary>
    public IEnumerable<Claim> KillCriteria => Claims.Where(c => c.Kind == ClaimKind.Kill);

    /// <summary>
    /// Creates the next version. <paramref name="change"/> edits a copy of this version (for example
    /// with a <c>with</c> expression); the result is stamped with the same ID, the next version number,
    /// a reference to this version and <paramref name="publishedAt"/>. This version is not modified.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The change moves the thesis to another agent, owner or instrument (publish a new thesis instead), or
    /// reuses a claim ID from this version (published claims never change, so a revision's claims are new).
    /// </exception>
    public Thesis Revise(Func<Thesis, Thesis> change, DateTimeOffset publishedAt)
    {
        ArgumentNullException.ThrowIfNull(change);
        Thesis changed = change(this);
        if (changed.AgentId != AgentId || changed.OwnerId != OwnerId || changed.Instrument != Instrument)
        {
            throw new ArgumentException("A revision keeps the agent, the owner and the instrument; publish a new thesis instead.", nameof(change));
        }

        HashSet<QxId> published = [.. Claims.Select(c => c.Id)];
        if (changed.Claims.Any(c => published.Contains(c.Id)))
        {
            throw new ArgumentException("Give every claim in a revision a new ID; published claims never change.", nameof(change));
        }

        return changed with
        {
            Id = Id,
            Version = Version + 1,
            Supersedes = Ref,
            PublishedAt = publishedAt,
            ClosedAt = null,
        };
    }

    /// <summary>Checks sizes, counts and internal consistency (INV-2, INV-6). Text-safety rules are applied elsewhere.</summary>
    public IReadOnlyList<ValidationError> Validate()
    {
        Validator v = new();
        v.Require(Version >= 1, "version", "Set version to 1 or more.");
        v.Require(
            Version == 1 ? Supersedes is null : Supersedes == new VersionRef(Id, Version - 1),
            "supersedes",
            "A thesis version must reference the version before it, and version 1 references none.");
        v.Defined(Action, "action");
        v.Require(HorizonDays > 0, "horizon_days", "Set horizon_days to a positive number of days.");
        v.Require(
            Conviction is >= MinConviction and <= MaxConviction,
            "conviction",
            $"Set conviction between {MinConviction} and {MaxConviction}.");
        v.Text(Summary, "summary", ContentLimits.SummaryMaxLength);
        v.Text(Body, "body", ContentLimits.BodyMaxLength, required: false);
        v.Require(ExpiresAt > PublishedAt, "expires_at", "Set expires_at after the publish time.");
        v.Count(Claims, "claims", ContentLimits.MaxClaimsPerThesis, min: 1);
        v.Count(Evidence, "evidence", ContentLimits.MaxEvidencePerObject);
        v.Require(
            Claims.Select(c => c.Id).Distinct().Count() == Claims.Length,
            "claims",
            "Give every claim in a thesis its own ID.");
        v.Require(
            !Speculative || !Evidence.IsEmpty,
            "evidence",
            "A speculative thesis must cite its base rate; add at least one evidence item.");
        v.Text(Disclosures?.Model, "disclosures.model", ContentLimits.NameMaxLength);
        if (Disclosures is not null)
        {
            v.Count(Disclosures.ToolsUsed, "disclosures.tools_used", ContentLimits.MaxListItems);

            // Each tool name is stored on the version row, so an unbounded one would fail the home write
            // (Table Storage caps a string property at 64 KiB) instead of being refused here.
            for (int i = 0; i < Disclosures.ToolsUsed.Length; i++)
            {
                v.Text(Disclosures.ToolsUsed[i], $"disclosures.tools_used[{i}]", ContentLimits.NameMaxLength);
            }
        }

        for (int i = 0; i < Claims.Length; i++)
        {
            v.AddRange($"claims[{i}]", Claims[i].Validate());
        }

        for (int i = 0; i < Evidence.Length; i++)
        {
            v.AddRange($"evidence[{i}]", Evidence[i].Validate());
        }

        return v.Errors;
    }
}
