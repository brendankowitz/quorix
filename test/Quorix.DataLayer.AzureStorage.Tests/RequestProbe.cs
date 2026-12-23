// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Data.Tables;
using Quorix.DataLayer.AzureStorage.Tables;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>
/// Records the requests of one set of tables, and runs another writer's work once, right before the first request that
/// <paramref name="when"/> picks from the readable URL and the number of transactions sent so far, this one included.
/// </summary>
internal sealed class RequestProbe(Func<string, int, bool>? when = null, Func<Task>? other = null) : HttpPipelinePolicy
{
    private Func<Task>? _other = other;

    /// <summary>The URL of each request, decoded.</summary>
    public List<string> Requests { get; } = [];

    public int Transactions => Requests.Count(IsTransaction);

    /// <summary>Reads of every state row of a claim, which only a read of the whole claim makes.</summary>
    public int ClaimScans => Requests.Count(r => r.Contains("ge '~s:'", StringComparison.Ordinal));

    public bool Ran => _other is null;

    public StorageTables Tables(AzuriteFixture fixture)
    {
        TableClientOptions options = new();
        options.AddPolicy(this, HttpPipelinePosition.PerCall);
        return new StorageTables(new TableServiceClient(fixture.ConnectionString, options), fixture.Prefix);
    }

    public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline) => throw new NotSupportedException();

    public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
    {
        string url = Uri.UnescapeDataString(message.Request.Uri.ToString()).Replace('+', ' ');
        Requests.Add(url);
        if (when?.Invoke(url, Transactions) == true && Interlocked.Exchange(ref _other, null) is { } run)
        {
            await run();
        }

        await ProcessNextAsync(message, pipeline);
    }

    private static bool IsTransaction(string url) => url.Contains("$batch", StringComparison.Ordinal);
}
