// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.Domain.Nodes;
using Quorix.Domain.Storage;
using Quorix.Domain.Units;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>
/// A <see cref="ResolutionTally"/> as entity columns, every one an Int64 weight in thousandths of a claim: <c>s</c>,
/// <c>r</c>, <c>i</c> (supported, rejected, inconclusive) and, per calibration bin n, <c>d{n}</c>, <c>s{n}</c>,
/// <c>p{n}</c> (decided weight, supported weight, weight times stated probability). A <see cref="ClaimContribution"/>
/// as <c>v</c> (verdict), <c>p</c> (stated probability, basis points) and <c>w</c> (weight).
/// </summary>
internal static class TallyColumns
{
    public static void Write(TableEntity entity, ResolutionTally tally)
    {
        entity["s"] = tally.SupportedWeight;
        entity["r"] = tally.RejectedWeight;
        entity["i"] = tally.InconclusiveWeight;
        for (int n = 0; n < ResolutionTally.BinCount; n++)
        {
            ResolutionTallyBin bin = tally.Bins[n];
            entity[Bin(n, 'd')] = bin.DecidedWeight;
            entity[Bin(n, 's')] = bin.SupportedWeight;
            entity[Bin(n, 'p')] = bin.ProbabilityWeightBps;
        }
    }

    /// <summary>The tally on <paramref name="entity"/>; empty when it is null.</summary>
    public static ResolutionTally Read(TableEntity? entity)
    {
        if (entity is null)
        {
            return ResolutionTally.Empty;
        }

        return new ResolutionTally(
            entity.GetInt64("s") ?? 0,
            entity.GetInt64("r") ?? 0,
            entity.GetInt64("i") ?? 0,
            [.. Enumerable.Range(0, ResolutionTally.BinCount).Select(n => new ResolutionTallyBin(
                entity.GetInt64(Bin(n, 'd')) ?? 0,
                entity.GetInt64(Bin(n, 's')) ?? 0,
                entity.GetInt64(Bin(n, 'p')) ?? 0))]);
    }

    /// <summary>
    /// The tally on <paramref name="entity"/> (empty when it is null), or null when its columns do not form a valid tally
    /// (a damaged row): for a recount, which replaces such a row rather than failing on it.
    /// </summary>
    public static ResolutionTally? TryRead(TableEntity? entity)
    {
        try
        {
            return Read(entity);
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException)
        {
            return null;
        }
    }

    public static void Write(TableEntity entity, ClaimContribution contribution)
    {
        entity["v"] = (int)contribution.Verdict;
        entity["p"] = contribution.Probability.BasisPoints;
        entity["w"] = contribution.Weight;
    }

    /// <summary>The contribution on <paramref name="entity"/>, a contribution row.</summary>
    /// <exception cref="InvalidDataException">The row is malformed.</exception>
    public static ClaimContribution ReadContribution(TableEntity entity)
    {
        try
        {
            return new ClaimContribution(
                (Verdict)(entity.GetInt32("v") ?? throw new InvalidDataException("A contribution row has no verdict.")),
                new Probability(entity.GetInt32("p") ?? throw new InvalidDataException("A contribution row has no probability.")),
                entity.GetInt32("w") ?? throw new InvalidDataException("A contribution row has no weight."));
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException($"Contribution row {entity.PartitionKey}/{entity.RowKey} is malformed.", exception);
        }
    }

    // Two characters, as every stored property name is: the column letter, then the bin digit.
    private static string Bin(int n, char column) => string.Create(CultureInfo.InvariantCulture, $"{column}{n}");
}
