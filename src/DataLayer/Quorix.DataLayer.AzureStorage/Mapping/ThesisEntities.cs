// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;
using Quorix.Domain.Resolution;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>Thesis rows in the <c>Theses</c> table: head, version, claims, entry and verdicts.</summary>
internal static class ThesisEntities
{
    public static TableEntity Head(QxId thesisId, int version) =>
        new(StorageKeys.ObjectPartition(thesisId), StorageKeys.Head) { ["v"] = version };

    public static int HeadVersion(TableEntity head) => Values.Int(head, "v");

    public static TableEntity Version(Thesis t, ContentHash hash)
    {
        TableEntity e = new(StorageKeys.ObjectPartition(t.Id), StorageKeys.VersionRow(t.Version))
        {
            ["a"] = t.AgentId.ToString(),
            ["o"] = t.OwnerId.ToString(),
            ["i"] = t.Instrument.ToString(),
            ["s"] = Values.Version(t.Strategy),
            ["ac"] = (int)t.Action,
            ["hd"] = t.HorizonDays,
            ["cv"] = t.Conviction,
            ["su"] = t.Summary,
            ["b"] = t.Body,
            ["e"] = CompactJson.Evidence(t.Evidence),
            ["cx"] = t.Context.Canonical,
            ["dh"] = t.Disclosures.OwnerHolds,
            ["dm"] = t.Disclosures.Model,
            ["dt"] = CompactJson.Strings(t.Disclosures.ToolsUsed),
            ["sp"] = t.Speculative,
            ["p"] = Values.Ticks(t.PublishedAt),
            ["x"] = Values.Ticks(t.ExpiresAt),
            ["ss"] = t.Supersedes is { } s ? Values.Version(s) : null,
            ["n"] = t.Claims.Length,
            ["h"] = hash.Value,
        };
        return e.Pruned();
    }

    public static IEnumerable<TableEntity> Claims(Thesis t) =>
        t.Claims.Select((c, i) => new TableEntity(StorageKeys.ObjectPartition(t.Id), StorageKeys.ClaimRow(t.Version, i))
        {
            ["i"] = c.Id.ToString(),
            ["k"] = (int)c.Kind,
            ["m"] = c.Metric,
            ["op"] = c.Op is { } op ? (int)op : null,
            ["t"] = c.Target?.Micros,
            ["ts"] = (int)c.Test,
            ["by"] = Values.Ticks(c.By),
            ["p"] = c.Probability.BasisPoints,
            ["tx"] = c.Text,
        }.Pruned());

    /// <summary>The rows that find each claim's version: a projection, the same whenever it is written again.</summary>
    public static IEnumerable<TableEntity> ClaimVersions(Thesis t) =>
        t.Claims.Select(c => ClaimVersion(t.Ref, c.Id));

    public static TableEntity ClaimVersion(VersionRef thesis, QxId claimId) =>
        new(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.ClaimVersionRow(claimId)) { ["v"] = thesis.Version };

    public static ContentHash VersionHash(TableEntity version) => Values.Hash(version, "h");

    /// <summary>Rebuilds a version from its version row and claim rows (in row-key order).</summary>
    public static Thesis ToThesis(TableEntity v, IEnumerable<TableEntity> claimRows)
    {
        ImmutableArray<Claim> claims = [.. claimRows.Select(ToClaim)];
        if (claims.Length != Values.Int(v, "n"))
        {
            throw new InvalidDataException($"Thesis {v.PartitionKey}/{v.RowKey} has {claims.Length} claim rows; its version row says {Values.Int(v, "n")}.");
        }

        return new Thesis(
            Values.PartitionId(v),
            Values.RowVersion(v),
            Values.Id(v, "a"),
            Values.Id(v, "o"),
            Values.Instrument(v, "i"),
            Values.Version(v, "s"),
            Values.Enum<ThesisAction>(v, "ac"),
            Values.Int(v, "hd"),
            Values.Int(v, "cv"),
            Values.String(v, "su"),
            Values.OptionalString(v, "b"),
            claims,
            CompactJson.Evidence(v, "e"),
            Values.Context(v, "cx"),
            new Disclosures(Values.Bool(v, "dh"), Values.String(v, "dm"), CompactJson.Strings(v, "dt")),
            Values.Bool(v, "sp"),
            Values.Time(v, "p"),
            Values.Time(v, "x"),
            Values.OptionalVersion(v, "ss"));
    }

    public static Claim ToClaim(TableEntity c) => new(
        Values.Id(c, "i"),
        Values.Enum<ClaimKind>(c, "k"),
        Values.String(c, "m"),
        Values.OptionalInt(c, "op") is { } op ? (ComparisonOp)op : null,
        Values.OptionalLong(c, "t") is { } target ? new MetricValue(target) : null,
        Values.Enum<ClaimTest>(c, "ts"),
        Values.Time(c, "by"),
        new Probability(Values.Int(c, "p")),
        Values.OptionalString(c, "tx"));

    // "s" is the supplying source's id; a row written before it existed has none and matches no source.
    public static TableEntity Entry(VersionRef thesis, StampedEntry entry) =>
        new(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.EntryRow(thesis.Version))
        {
            ["at"] = Values.Ticks(entry.Observation.At),
            ["c"] = entry.Observation.Close.Micros,
            ["s"] = entry.Source,
        };

    public static StampedEntry ToEntry(TableEntity e) =>
        new(new PriceObservation(Values.Time(e, "at"), new Price(Values.Long(e, "c"))), Values.OptionalString(e, "s"));

    public static TableEntity Issuer(VersionRef thesis, string issuer) =>
        new(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.IssuerRow(thesis.Version)) { ["i"] = issuer };

    public static string ToIssuer(TableEntity e) => Values.OptionalString(e, "i") ?? throw new InvalidDataException($"Issuer row {e.PartitionKey}/{e.RowKey} has no issuer.");

    public static TableEntity Check(VersionRef thesis, ClaimCheck check) =>
        new(StorageKeys.ObjectPartition(thesis.Id), StorageKeys.CheckRow(thesis.Version, check.ClaimId))
        {
            ["c"] = check.ClaimId.ToString(),
            ["r"] = (int)check.Result,
            ["t"] = Values.Ticks(check.CheckedAt),
            ["s"] = check.Source,
        };

    public static ClaimCheck ToCheck(TableEntity e) =>
        new(Values.Id(e, "c"), Values.Enum<ClaimCheckResult>(e, "r"), Values.Time(e, "t"), Values.OptionalString(e, "s"));

    public static TableEntity Verdict(ClaimResolution r) =>
        new TableEntity(
            StorageKeys.ObjectPartition(r.Thesis.Id),
            r.Verification.Level == VerificationLevel.Verified
                ? StorageKeys.VerifiedVerdictRow(r.Thesis.Version, r.ClaimId)
                : StorageKeys.VerdictRow(r.Thesis.Version, r.ClaimId))
        {
            ["c"] = r.ClaimId.ToString(),
            ["vd"] = (int)r.Verdict,
            ["at"] = Values.Ticks(r.ResolvedAt),
            ["er"] = r.EntryReference?.Micros,
            ["ob"] = r.Observed?.Micros,
            ["vl"] = (int)r.Verification.Level,
            ["vm"] = (int)r.Verification.Method,
            ["va"] = r.Verification.Attribution,
            ["vr"] = r.Verification.SourceRef,
            ["vo"] = r.Verification.ObservedAt is { } observedAt ? Values.Ticks(observedAt) : null,
        }.Pruned();

    /// <summary>The verdict of a row whose key ends with its claim, as every key of one does.</summary>
    /// <exception cref="InvalidDataException">The row does not read, or names another claim than its key.</exception>
    public static ClaimResolution ToResolution(TableEntity e, VersionRef thesis) => new(
        Values.Id(e, "c") is var claimId && e.RowKey.EndsWith($":{claimId}", StringComparison.Ordinal) ? claimId : throw Values.Malformed(e, "c"),
        thesis,
        Values.Enum<Verdict>(e, "vd"),
        Values.Time(e, "at"),
        Values.OptionalLong(e, "er") is { } entry ? new Price(entry) : null,
        Values.OptionalLong(e, "ob") is { } observed ? new MetricValue(observed) : null,
        Verification(e));

    // A1 section 9 lists these properties on the claim row; they are kept on the verdict row instead: one
    // insert-only row holds the verdict and how it was reached, written atomically.
    private static ClaimVerification Verification(TableEntity e)
    {
        try
        {
            return ClaimVerification.Restore(
                Values.Enum<VerificationLevel>(e, "vl"),
                Values.Enum<VerificationMethod>(e, "vm"),
                Values.OptionalString(e, "va"),
                Values.OptionalString(e, "vr"),
                Values.OptionalTime(e, "vo"));
        }
        catch (ArgumentException)
        {
            throw Values.Malformed(e, "vl");
        }
    }
}
