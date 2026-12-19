// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Application.Results;
using Quorix.Domain.Storage;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// How a scheduled job tells one item's own failure from one that stops the run.
/// </summary>
/// <remarks>
/// An item's own failure is what the code throws about that item's data: an invalid operation on it (an
/// enforcement history over its bound, a profile that kept changing, a malformed obligation), malformed text, or
/// an argument the item supplied. The job logs it, backs that item off where it keeps state for it, and goes on,
/// so one bad item cannot stop every later run at the same place. Everything else stops the run: cancellation,
/// and every storage or network fault (the storage SDK's request failures, I/O, HTTP and time-outs), which no
/// other item would get past either. <see cref="ObjectDisposedException"/> is an invalid operation but means
/// the host is shutting down, so it stops the run too.
/// </remarks>
internal static class JobFailures
{
    /// <summary>A rebuild's refusal while an aggregates reset is in progress (<see cref="ResetAggregates"/>).</summary>
    public static QxError ResetInProgress { get; } =
        QxError.Conflict("An aggregates reset is in progress; run the rebuild again once aggregates-reset reports finished.");

    /// <summary>True when <paramref name="exception"/> is the item's own failure and the run may go on.</summary>
    public static bool IsItemFailure(Exception exception, CancellationToken cancellationToken) =>
        !cancellationToken.IsCancellationRequested
        && exception is (InvalidOperationException and not ObjectDisposedException) or FormatException or InvalidDataException or ArgumentException;

    /// <summary>
    /// Saves the position a run reached before a failure that stops it, so the next run starts from the page it
    /// stopped on. Best effort: a save that fails as well (the same storage fault, or another run's newer position)
    /// is dropped, so the failure that stopped the run is the one its caller sees.
    /// </summary>
    public static async Task TrySaveProgressAsync(IJobCheckpointStore checkpoints, string job, string? position, VersionToken? expected, CancellationToken cancellationToken)
    {
        try
        {
            await checkpoints.SaveAsync(job, position, expected, cancellationToken);
        }
        catch (Exception) when (!cancellationToken.IsCancellationRequested)
        {
            // The run's own failure is rethrown by the caller; this one would only hide it.
        }
    }
}
