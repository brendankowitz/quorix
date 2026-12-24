// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Quorix.Application.Views;

namespace Quorix.Api.Tests;

/// <summary>
/// The C# view DTOs against the web's contract examples (<c>web/src/lib/fixtures/contract/*.json</c>,
/// generated from the TypeScript fixtures that <c>models.ts</c> type-checks). Every object in an example
/// must have exactly the DTO's properties, camelCased, each with a compatible JSON type; a null in an
/// example needs a nullable property. So a field added, renamed or retyped on either side fails here.
/// </summary>
public sealed class ViewContractTests
{
    // Optional in models.ts (`minimum?:`), so the examples may leave it out.
    private static readonly HashSet<string> MayBeAbsent = [$"{nameof(SampleSize)}.{nameof(SampleSize.Minimum)}"];

    private static readonly NullabilityInfoContext Nullability = new();

    public static TheoryData<string, Type> Views() => new()
    {
        { "market-map", typeof(MarketMapView) },
        { "instrument", typeof(InstrumentView) },
        { "instrument-proposed", typeof(InstrumentView) },
        { "thesis", typeof(ThesisView) },
        { "agent", typeof(AgentView) },
        { "claim-verification", typeof(ClaimVerificationView) },
        { "verifier-profile", typeof(VerifierProfile) },
        { "learning", typeof(LearningView) },
        { "learnings", typeof(LearningsView) },
        { "leaderboards", typeof(LeaderboardsView) },
        { "agents", typeof(AgentsView) },
        { "enforcement", typeof(EnforcementView) },
        { "search", typeof(SearchView) },
        { "graph", typeof(GraphView) },
        { "strategies", typeof(StrategiesView) },
        { "strategy", typeof(StrategyView) },
    };

    [Theory]
    [MemberData(nameof(Views))]
    public void GivenTheWebsContractExample_WhenComparedWithTheDto_ThenEveryFieldMatchesByNameAndJsonType(string example, Type view)
    {
        // Arrange
        JsonNode json = JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "web", "src", "lib", "fixtures", "contract", example + ".json")))!;
        List<string> failures = [];

        // Act
        CompareObject(json, view, "$", failures);

        // Assert
        failures.ShouldBeEmpty();
    }

    [Fact]
    public void GivenAnExampleWithAFieldRenamedRetypedAndNulled_WhenCompared_ThenEachDifferenceIsReported()
    {
        // Arrange: a control, so a comparison that silently passes everything cannot go unnoticed.
        JsonObject json = JsonNode.Parse(File.ReadAllText(Path.Combine(RepositoryRoot(), "web", "src", "lib", "fixtures", "contract", "thesis.json")))!.AsObject();
        json["horizon"] = json["horizonMonths"]!.DeepClone();
        json.Remove("horizonMonths");
        json["version"] = "1";
        json["body"] = null;

        // Act
        List<string> failures = Check(json, typeof(ThesisView));

        // Assert
        failures.Count.ShouldBe(4, string.Join(Environment.NewLine, failures));
    }

    /// <summary>Checks a JSON value against a DTO shape; shared with the endpoint tests for live responses.</summary>
    internal static List<string> Check(JsonNode json, Type view)
    {
        List<string> failures = [];
        CompareObject(json, view, "$", failures);
        return failures;
    }

    internal static string RepositoryRoot()
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Quorix.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("Quorix.slnx was not found above the test output directory.");
    }

    private static void CompareObject(JsonNode? json, Type type, string path, List<string> failures)
    {
        if (json is not JsonObject obj)
        {
            failures.Add($"{path}: expected an object for {type.Name}.");
            return;
        }

        PropertyInfo[] properties = [.. type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetCustomAttribute<System.Text.Json.Serialization.JsonIgnoreAttribute>() is null)];
        Dictionary<string, PropertyInfo> byName = properties.ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name), StringComparer.Ordinal);
        foreach (string extra in obj.Select(p => p.Key).Where(k => !byName.ContainsKey(k)))
        {
            failures.Add($"{path}.{extra}: in the web contract but not on {type.Name}.");
        }

        foreach ((string name, PropertyInfo property) in byName)
        {
            if (!obj.ContainsKey(name))
            {
                if (!MayBeAbsent.Contains($"{type.Name}.{property.Name}"))
                {
                    failures.Add($"{path}.{name}: on {type.Name} but not in the web contract.");
                }

                continue;
            }

            CompareValue(obj[name], property.PropertyType, Nullability.Create(property), $"{path}.{name}", failures);
        }
    }

    private static void CompareValue(JsonNode? json, Type type, NullabilityInfo nullability, string path, List<string> failures)
    {
        Type? underlying = Nullable.GetUnderlyingType(type);
        if (json is null)
        {
            if (underlying is null && nullability.ReadState != NullabilityState.Nullable)
            {
                failures.Add($"{path}: null in the web contract but {type.Name} is not nullable.");
            }

            return;
        }

        type = underlying ?? type;
        if (type == typeof(string))
        {
            Expect(json, JsonValueKind.String, path, failures);
        }
        else if (type == typeof(bool))
        {
            if (json.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
            {
                failures.Add($"{path}: expected a boolean.");
            }
        }
        else if (type == typeof(int) || type == typeof(long))
        {
            if (Expect(json, JsonValueKind.Number, path, failures) && !json.AsValue().TryGetValue(out long _))
            {
                failures.Add($"{path}: expected an integer ({type.Name}).");
            }
        }
        else if (type == typeof(double) || type == typeof(decimal))
        {
            Expect(json, JsonValueKind.Number, path, failures);
        }
        else if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
        {
            if (json is not JsonArray array)
            {
                failures.Add($"{path}: expected an array.");
                return;
            }

            for (int i = 0; i < array.Count; i++)
            {
                CompareValue(array[i], type.GetGenericArguments()[0], nullability.GenericTypeArguments[0], $"{path}[{i}]", failures);
            }
        }
        else
        {
            CompareObject(json, type, path, failures);
        }
    }

    private static bool Expect(JsonNode json, JsonValueKind kind, string path, List<string> failures)
    {
        if (json.GetValueKind() == kind)
        {
            return true;
        }

        failures.Add($"{path}: expected {kind}, found {json.GetValueKind()}.");
        return false;
    }
}
