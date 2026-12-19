// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;

namespace Quorix.DataLayer.AzureStorage.Mapping;

/// <summary>Reads a context back from its <see cref="Context.Canonical"/> form, which is how it is stored.</summary>
internal static class ContextCodec
{
    private static readonly Dictionary<string, ContextDimension> Dimensions =
        System.Enum.GetValues<ContextDimension>().ToDictionary(Context.DimensionName, StringComparer.Ordinal);

    public static Context Parse(string canonical)
    {
        ArgumentNullException.ThrowIfNull(canonical);
        if (canonical.Length == 0)
        {
            return Context.Any;
        }

        List<KeyValuePair<ContextDimension, IEnumerable<string>>> dimensions = [];
        foreach (string part in canonical.Split(';'))
        {
            int equals = part.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0 || !Dimensions.TryGetValue(part[..equals], out ContextDimension dimension))
            {
                throw new InvalidDataException($"Stored context '{canonical}' is malformed.");
            }

            dimensions.Add(new(dimension, part[(equals + 1)..].Split(',')));
        }

        return Context.TryCreate(dimensions, out Context? context, out string? error)
            ? context
            : throw new InvalidDataException($"Stored context '{canonical}' is malformed: {error}");
    }
}
