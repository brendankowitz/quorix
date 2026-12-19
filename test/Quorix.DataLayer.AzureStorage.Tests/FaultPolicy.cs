// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure;
using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Data.Tables;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>
/// Injects a failure into every request to one table, once per call (before the SDK's retries): a
/// service error, or a cancellation of a caller's token. Used to crash a store between its writes.
/// </summary>
public sealed class FaultPolicy(string tableName, Action onMatch) : HttpPipelinePolicy
{
    /// <summary>Requests that were failed.</summary>
    public int Injected { get; private set; }

    /// <summary>A table service client whose requests to <paramref name="tableName"/> fail as <paramref name="onMatch"/> decides.</summary>
    public static (TableServiceClient Client, FaultPolicy Policy) Client(string connectionString, string tableName, Action onMatch)
    {
        FaultPolicy policy = new(tableName, onMatch);
        TableClientOptions options = new() { Retry = { MaxRetries = 0 } };
        options.AddPolicy(policy, HttpPipelinePosition.PerCall);
        return (new TableServiceClient(connectionString, options), policy);
    }

    /// <summary>Fails with a 503 from the "service".</summary>
    public static Action ServiceUnavailable => () => throw new RequestFailedException(503, "Injected fault.");

    public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
    {
        Inject(message);
        ProcessNext(message, pipeline);
    }

    public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
    {
        Inject(message);
        await ProcessNextAsync(message, pipeline);
    }

    private void Inject(HttpMessage message)
    {
        ArgumentNullException.ThrowIfNull(message);
        string path = message.Request.Uri.Path;
        if (path.Contains("/" + tableName + "(", StringComparison.Ordinal) || path.EndsWith("/" + tableName, StringComparison.Ordinal))
        {
            Injected++;
            onMatch();
            message.CancellationToken.ThrowIfCancellationRequested();
        }
    }
}
