// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Storage;

namespace Quorix.Domain.Tests.Storage;

public sealed class ContentQuarantineCursorTests
{
    [Fact]
    public void GivenACursor_WhenItsTextIsReadBack_ThenItNamesTheSamePlace()
    {
        DateTimeOffset start = new DateTimeOffset(2026, 3, 1, 12, 0, 0, TimeSpan.FromHours(10)).AddTicks(1);
        ContentQuarantineCursor cursor = new(start, QxId.MinAt(start.AddHours(2)));

        ContentQuarantineCursor.TryParse(cursor.ToString()).ShouldBe(cursor);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-id")]
    [InlineData("ea_038MNJWNTEWMW")]
    [InlineData("639000000000000000")]
    [InlineData("639000000000000000.th_038MNJWNTEWMW")]
    [InlineData("639000000000000000.ea_038MNJWNTEWMW.1")]
    [InlineData("-1.ea_038MNJWNTEWMW")]
    [InlineData("9223372036854775807.ea_038MNJWNTEWMW")]
    public void GivenAnythingElse_WhenItIsRead_ThenItIsNoCursor(string text) =>
        ContentQuarantineCursor.TryParse(text).ShouldBeNull();
}
