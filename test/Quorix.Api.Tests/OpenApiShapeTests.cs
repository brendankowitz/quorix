// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Text.Json.Nodes;
using Quorix.Api.Tests.Infrastructure;

namespace Quorix.Api.Tests;

/// <summary>Controls for <see cref="OpenApiShape"/>, so a comparison that passes everything cannot go unnoticed.</summary>
public sealed class OpenApiShapeTests
{
    [Theory]
    [InlineData("integer", "2", true)]
    [InlineData("integer", "0.01", false)]
    [InlineData("number", "2", true)]
    [InlineData("number", "0.01", true)]
    [InlineData("integer", "\"2\"", false)]
    public void GivenANumberField_WhenComparedWithItsDocumentedType_ThenOnlyAWholeNumberIsAnInteger(string documented, string sent, bool matches)
    {
        // Arrange
        JsonObject schema = new() { ["type"] = "object", ["properties"] = new JsonObject { ["a"] = new JsonObject { ["type"] = documented } } };
        JsonObject document = JsonNode.Parse("""{"paths":{"/x":{"get":{"responses":{"200":{"content":{"application/json":{}}}}}}}}""")!.AsObject();
        document["paths"]!["/x"]!["get"]!["responses"]!["200"]!["content"]!["application/json"]!["schema"] = schema;

        // Act
        IReadOnlyList<string> failures = new OpenApiShape(document).Check("/x", "get", JsonNode.Parse($$"""{"a":{{sent}}}"""));

        // Assert
        (failures.Count == 0).ShouldBe(matches, string.Join(Environment.NewLine, failures));
    }
}
