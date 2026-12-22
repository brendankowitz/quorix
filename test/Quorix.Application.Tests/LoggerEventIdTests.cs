// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Reflection;
using Microsoft.Extensions.Logging;
using Quorix.Application.Standing;

namespace Quorix.Application.Tests;

/// <summary>Every <see cref="LoggerMessageAttribute"/> in the application and host assemblies uses its own event ID.</summary>
public sealed class LoggerEventIdTests
{
    [Fact]
    public void GivenEveryLoggerMessage_WhenEventIdsAreCompared_ThenNoTwoMethodsShareAnId()
    {
        Assembly[] assemblies =
        [
            typeof(StandingReader).Assembly,
            Load("Quorix.Api.dll"),
            Load("Quorix.Workers.dll"),
        ];
        Dictionary<int, string> seen = [];
        List<string> duplicates = [];
        foreach (Assembly assembly in assemblies)
        {
            foreach (Type type in Types(assembly))
            {
                foreach (MethodInfo method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                {
                    if (method.GetCustomAttribute<LoggerMessageAttribute>() is not { } message)
                    {
                        continue;
                    }

                    string name = $"{type.FullName}.{method.Name}";
                    if (seen.TryGetValue(message.EventId, out string? other))
                    {
                        duplicates.Add($"{message.EventId}: {other} and {name}");
                    }
                    else
                    {
                        seen[message.EventId] = name;
                    }
                }
            }
        }

        seen.ShouldContainKey(3045);
        seen.ShouldContainKey(4001);
        duplicates.ShouldBeEmpty();
    }

    private static IEnumerable<Type> Types(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException exception)
        {
            return exception.Types.OfType<Type>();
        }
    }

    private static Assembly Load(string fileName)
    {
        string? directory = AppContext.BaseDirectory;
        while (directory is not null && !File.Exists(Path.Combine(directory, "Quorix.slnx")))
        {
            directory = Directory.GetParent(directory)?.FullName;
        }

        directory.ShouldNotBeNull();
        string configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.Ordinal) ? "Release" : "Debug";
        string path = Directory.GetFiles(directory, fileName, SearchOption.AllDirectories)
            .Single(candidate => candidate.Contains($"{Path.DirectorySeparatorChar}src{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && candidate.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}{configuration}{Path.DirectorySeparatorChar}", StringComparison.Ordinal));
        string folder = Path.GetDirectoryName(path)!;
        AppDomain.CurrentDomain.AssemblyResolve += (_, args) =>
        {
            string candidate = Path.Combine(folder, new AssemblyName(args.Name).Name + ".dll");
            return File.Exists(candidate) ? Assembly.LoadFrom(candidate) : null;
        };
        return Assembly.LoadFrom(path);
    }
}
