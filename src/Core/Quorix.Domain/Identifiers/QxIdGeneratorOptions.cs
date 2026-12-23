// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Domain.Identifiers;

/// <summary>Configuration for <see cref="QxIdGenerator"/>.</summary>
public sealed record QxIdGeneratorOptions
{
    /// <summary>
    /// This process's instance number, 0-14, written into every ID it generates. Each process that
    /// creates IDs at the same time (API replicas, workers) must have a distinct value, typically the
    /// replica index from configuration; two instances with different numbers can never create the same ID.
    /// </summary>
    public int InstanceId
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            ArgumentOutOfRangeException.ThrowIfGreaterThan(value, QxId.MaxGeneratorInstance);
            field = value;
        }
    }
}
