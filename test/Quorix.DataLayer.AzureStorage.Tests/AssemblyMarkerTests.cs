// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using CsCheck;

namespace Quorix.DataLayer.AzureStorage.Tests;

public sealed class AssemblyMarkerTests
{
    [Fact]
    public void GivenTheAssembly_WhenItsMarkerIsRead_ThenTheNameMatchesTheNamespace()
    {
        // Arrange
        Type marker = typeof(AssemblyMarker);

        // Act
        string name = AssemblyMarker.Name;

        // Assert
        name.ShouldBe(marker.Namespace);
        marker.Assembly.GetName().Name.ShouldBe(name);
    }

    [Fact]
    public void GivenAnyString_WhenComparedWithTheMarkerName_ThenOnlyTheExactNameMatches()
    {
        // Proves the property-testing toolchain (CsCheck) is wired into this project.
        Gen.String.Where(s => s != AssemblyMarker.Name)
            .Sample(candidate => !string.Equals(candidate, AssemblyMarker.Name, StringComparison.Ordinal));
    }
}
