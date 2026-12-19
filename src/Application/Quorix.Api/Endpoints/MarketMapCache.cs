// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Concurrent;

namespace Quorix.Api.Endpoints;

/// <summary>
/// The last built market map per filter, reused for <see cref="Lifetime"/>. The map is anonymous and
/// scans every catalog instrument, so without this each request (and each ETag revalidation, whose
/// body must be rebuilt to hash) would repeat that scan. Keys are the contract's few filters, so the
/// cache is bounded. Concurrent misses share one build (single flight), which runs in its own scope so
/// that no caller's cancellation or disposal ends it; each caller still stops waiting on its own token.
/// Only successful views are kept. A build still running is joined however old it is, and the lifetime
/// counts from its completion, so builds never overlap. A moderation change reaches the map within
/// <see cref="Lifetime"/> plus one build. Thread-safe; one per process.
/// </summary>
internal sealed class MarketMapCache(TimeProvider timeProvider)
{
    /// <summary>How long a built map is served after its build finished.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(5);

    /// <summary>The longest one build may take before it is abandoned.</summary>
    public static readonly TimeSpan BuildTimeout = TimeSpan.FromSeconds(30);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    /// <summary>The cached view for <paramref name="filter"/>, or a new build of it.</summary>
    /// <param name="filter">A filter the contract allows; the caller validates it.</param>
    /// <param name="build">Builds the response; a result other than a view is returned but not kept.</param>
    /// <param name="isView">Whether a result may be kept.</param>
    /// <param name="cancellationToken">Stops this caller waiting; never stops the shared build.</param>
    public async Task<IResult> GetAsync(string filter, Func<CancellationToken, Task<IResult>> build, Func<IResult, bool> isView, CancellationToken cancellationToken)
    {
        while (true)
        {
            DateTimeOffset now = timeProvider.GetUtcNow();
            Entry current = _entries.GetOrAdd(filter, _ => Start(build));

            // An unfinished build is always joined, however long it runs (BuildTimeout bounds it), so slow
            // builds never overlap; the lifetime counts from completion.
            Task<Built> task = current.Build;
            if (task.IsFaulted || task.IsCanceled
                || (task.IsCompletedSuccessfully && (now - task.Result.At >= Lifetime || !isView(task.Result.Result))))
            {
                // Replace only the entry we looked at, so two callers do not both start a build.
                Entry next = Start(build);
                if (!_entries.TryUpdate(filter, next, current))
                {
                    continue;
                }

                current = next;
            }

            return (await current.Build.WaitAsync(cancellationToken)).Result;
        }
    }

    private Entry Start(Func<CancellationToken, Task<IResult>> build) =>
        new(new Lazy<Task<Built>>(() => Task.Run(async () =>
        {
            using CancellationTokenSource timeout = new(BuildTimeout);
            IResult result = await build(timeout.Token);
            return new Built(result, timeProvider.GetUtcNow());
        })));

    /// <summary>A finished build and when it finished.</summary>
    private sealed record Built(IResult Result, DateTimeOffset At);

    /// <summary>A build; it starts the first time it is awaited.</summary>
    private sealed class Entry(Lazy<Task<Built>> build)
    {
        public Task<Built> Build => build.Value;
    }
}
