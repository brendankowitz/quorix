// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Workers.Configuration;

/// <summary>Host settings, section <c>Workers</c>.</summary>
public sealed record WorkerOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Workers";

    /// <summary>
    /// <c>Azure</c> or <c>InMemory</c>. Unset means Azure when the storage connection strings or the
    /// <c>Storage</c> section are present; otherwise the host refuses to start, since a worker without the
    /// API's storage has nothing to do.
    /// </summary>
    public string? Storage { get; init; }

    /// <summary>
    /// A fixed ID-generator instance (tests, one-off tools). Unset: queue workers lease one from storage, as the
    /// API does, and jobs hold none (no job mints an ID).
    /// </summary>
    public int? InstanceId { get; init; }
}
