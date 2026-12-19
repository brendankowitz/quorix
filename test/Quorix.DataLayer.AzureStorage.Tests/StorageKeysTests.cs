// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Reflection;
using CsCheck;
using Quorix.DataLayer.AzureStorage.Tables;
using Quorix.Domain.Identifiers;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>INV-18: the key design orders lists newest first and keeps time out of busy partition keys.</summary>
public sealed class StorageKeysTests
{
    private static readonly DateTimeOffset Epoch = DateTimeOffset.UnixEpoch;

    private static readonly Gen<QxId> Ids =
        Gen.Select(Gen.Long[0, QxId.MaxUnixMilliseconds], Gen.Int[0, QxId.MaxInstance], Gen.Int[0, QxId.MaxSequence], QxId.Create);

    private static readonly Gen<DateTimeOffset> Times =
        Gen.Long[DateTimeOffset.MinValue.UtcTicks, DateTimeOffset.MaxValue.UtcTicks].Select(ticks => new DateTimeOffset(ticks, TimeSpan.Zero));

    [Fact]
    public void GivenAnyTwoIds_WhenComparingTheirReverseTimeKeys_ThenTheNewerIdSortsFirstWithFixedWidth() =>
        Gen.Select(Ids, Ids).Sample((a, b) =>
        {
            string ka = StorageKeys.ReverseTime(a);
            string kb = StorageKeys.ReverseTime(b);
            ka.Length.ShouldBe(kb.Length);
            return Math.Sign(string.CompareOrdinal(ka, kb)) == -Math.Sign(a.CompareTo(b));
        });

    [Fact]
    public void GivenAnyTwoTimes_WhenComparingTheirReverseTimeKeys_ThenTheLaterTimeSortsFirstWithFixedWidth() =>
        Gen.Select(Times, Times).Sample((a, b) =>
        {
            string ka = StorageKeys.ReverseTime(a);
            string kb = StorageKeys.ReverseTime(b);
            ka.Length.ShouldBe(kb.Length);
            return Math.Sign(string.CompareOrdinal(ka, kb)) == -Math.Sign(a.CompareTo(b));
        });

    [Fact]
    public void GivenThesisIds_WhenBuildingListRows_ThenTheyListNewestFirst() =>
        Gen.Select(Ids, Ids).Sample((a, b) =>
            Math.Sign(string.CompareOrdinal(StorageKeys.ThesisListRow(a), StorageKeys.ThesisListRow(b))) == -Math.Sign(a.CompareTo(b)));

    [Fact]
    public void GivenAMarketAndADay_WhenBuildingTheDuePartition_ThenItIsTheMarketAndTheCompactDate()
    {
        StorageKeys.DuePartition("NYSE", new DateOnly(2026, 3, 20)).ShouldBe("NYSE:20260320");
        StorageKeys.DuePartition("NYSE", new DateOnly(2026, 3, 21)).ShouldNotBe(StorageKeys.DuePartition("NYSE", new DateOnly(2026, 3, 20)));
        StorageKeys.DuePartition("LSE", new DateOnly(2026, 3, 20)).ShouldNotBe(StorageKeys.DuePartition("NYSE", new DateOnly(2026, 3, 20)));
        Should.Throw<ArgumentException>(() => StorageKeys.DuePartition(string.Empty, new DateOnly(2026, 3, 20)));
    }

    [Fact]
    public void GivenThePartitionKeyBuilders_WhenInspectingTheirParameters_ThenOnlyTheDuePartitionTakesATime()
    {
        Type[] timeTypes = [typeof(DateTimeOffset), typeof(DateTime), typeof(DateOnly), typeof(TimeSpan)];
        string[] timed = [.. typeof(StorageKeys).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .Where(m => m.Name.EndsWith("Partition", StringComparison.Ordinal))
            .Where(m => m.GetParameters().Any(p => timeTypes.Contains(p.ParameterType)))
            .Select(m => m.Name)
            .Distinct()];

        timed.ShouldBe([nameof(StorageKeys.DuePartition)]);
    }

    [Fact]
    public void GivenIdsMintedAtDifferentTimes_WhenBuildingObjectPartitions_ThenThePartitionIsTheIdItself()
    {
        QxId early = QxId.Create(Epoch.AddYears(56), 1, 1);
        StorageKeys.ObjectPartition(early).ShouldBe(early.ToString());
    }

    [Theory]
    [InlineData("ab", "ac")]
    [InlineData("v:000001:", "v:000001;")]
    public void GivenAPrefix_WhenComputingItsEnd_ThenTheLastCharacterIsIncremented(string prefix, string end) =>
        StorageKeys.PrefixEnd(prefix).ShouldBe(end);
}
