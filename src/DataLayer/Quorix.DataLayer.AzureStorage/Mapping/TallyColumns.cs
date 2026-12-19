// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Azure.Data.Tables;
using Quorix.Domain.Storage;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>
/// A <see cref="ResolutionTally"/> as entity columns: <c>s</c>, <c>r</c>, <c>i</c> (supported, rejected, inconclusive)
/// and, per calibration bin n, <c>b{n}d</c>, <c>b{n}s</c>, <c>b{n}p</c> (decided, supported, probability sum).
/// </summary>
internal static class TallyColumns
{
    public static void Write(TableEntity entity, ResolutionTally tally)
    {
        entity["s"] = tally.Supported;
        entity["r"] = tally.Rejected;
        entity["i"] = tally.Inconclusive;
        for (int n = 0; n < ResolutionTally.BinCount; n++)
        {
            ResolutionTallyBin bin = tally.Bins[n];
            entity[Bin(n, 'd')] = bin.Decided;
            entity[Bin(n, 's')] = bin.Supported;
            entity[Bin(n, 'p')] = bin.ProbabilitySumBps;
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
            entity.GetInt32("s") ?? 0,
            entity.GetInt32("r") ?? 0,
            entity.GetInt32("i") ?? 0,
            [.. Enumerable.Range(0, ResolutionTally.BinCount).Select(n => new ResolutionTallyBin(
                entity.GetInt32(Bin(n, 'd')) ?? 0,
                entity.GetInt32(Bin(n, 's')) ?? 0,
                entity.GetInt64(Bin(n, 'p')) ?? 0))]);
    }

    // Two characters, as every stored property name is: the column letter, then the bin digit.
    private static string Bin(int n, char column) => string.Create(CultureInfo.InvariantCulture, $"{column}{n}");
}
