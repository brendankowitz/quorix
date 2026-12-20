// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Globalization;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// One entry in an agent's append-only retrospective log (<see cref="IThesisStore.ListRetrospectiveLogAsync"/>): a
/// trigger that made one of the agent's versions owe a retrospective, at the time it became readable.
/// </summary>
/// <param name="Thesis">The thesis version.</param>
/// <param name="Trigger">What happened.</param>
/// <param name="At">When it happened (the trigger time).</param>
/// <param name="LoggedAt">
/// The entry's time: the later of the trigger time and when the entry was written (or, for a trigger projected before
/// the log existed, when its trigger history row was), so no entry is ever written dated before its writing began.
/// Never moved once written.
/// </param>
public sealed record RetrospectiveLogEntry(VersionRef Thesis, RetroTrigger Trigger, DateTimeOffset At, DateTimeOffset LoggedAt)
{
    /// <summary>
    /// The entry's key: the log lists entries in ordinal order of it, which is the order of <see cref="LoggedAt"/>, then
    /// the thesis, version and trigger.
    /// </summary>
    public string Key => KeyOf(LoggedAt, Thesis, Trigger);

    /// <summary>The key of an entry (<see cref="Key"/>).</summary>
    public static string KeyOf(DateTimeOffset loggedAt, VersionRef thesis, RetroTrigger trigger) =>
        string.Create(CultureInfo.InvariantCulture, $"{loggedAt.UtcTicks:D19}:{thesis.Id}:{thesis.Version:D6}:{(int)trigger}");

    /// <summary>The first key an entry logged at or after <paramref name="loggedAt"/> can have.</summary>
    public static string KeyFrom(DateTimeOffset loggedAt) =>
        string.Create(CultureInfo.InvariantCulture, $"{loggedAt.UtcTicks:D19}:");

    /// <summary>A key past every entry of <paramref name="thesis"/> logged at <paramref name="loggedAt"/>, and before every later one.</summary>
    public static string KeyAfter(DateTimeOffset loggedAt, VersionRef thesis) =>
        string.Create(CultureInfo.InvariantCulture, $"{loggedAt.UtcTicks:D19}:{thesis.Id}:{thesis.Version:D6};");

    /// <summary>A key past every entry logged at or before <paramref name="loggedAt"/>.</summary>
    public static string KeyAfter(DateTimeOffset loggedAt) =>
        string.Create(CultureInfo.InvariantCulture, $"{loggedAt.UtcTicks:D19};");
}
