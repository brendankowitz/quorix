// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Frozen;
using System.Reflection;
using Quorix.Application.Results;

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>
/// An <see cref="IServerVocabulary"/> over fixed lists, with the server's own case rules: MCP tool names and error
/// codes match exactly (ordinal), as the server looks tools up and writes codes; REST routes, with or without the
/// method, match ignoring case, as routing matches paths and HTTP methods. The application layer's default knows
/// <see cref="QxErrorCodes"/> and no tools or routes; the host replaces it.
/// </summary>
public sealed class FixedServerVocabulary(IEnumerable<string> tools, IEnumerable<string> routes, IEnumerable<string> errorCodes) : IServerVocabulary
{
    private readonly FrozenSet<string> _tools = tools.ToFrozenSet(StringComparer.Ordinal);

    private readonly FrozenSet<string> _routes = routes.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private readonly FrozenSet<string> _errorCodes = errorCodes.ToFrozenSet(StringComparer.Ordinal);

    /// <summary>The application layer's own error codes.</summary>
    public static IReadOnlyList<string> ApplicationErrorCodes { get; } = ConstantsOf(typeof(QxErrorCodes));

    public bool IsTool(string value) => _tools.Contains(value) || _routes.Contains(value);

    public bool IsErrorCode(string value) => _errorCodes.Contains(value);

    /// <summary>The values of the public string constants of <paramref name="type"/>.</summary>
    public static IReadOnlyList<string> ConstantsOf(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return [.. type.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)];
    }
}
