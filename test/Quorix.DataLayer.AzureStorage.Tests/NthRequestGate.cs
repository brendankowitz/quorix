// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Data.Tables;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>
/// Holds the <c>n</c>th request (1-based) to one table until <see cref="Release"/>, letting every other request
/// through, so a test can run another writer at one exact step of a multi-request operation. Entity-group
/// transactions are sent to <see cref="Batch"/>, not to their table, so a gate on <see cref="Batch"/> counts them.
/// </summary>
public sealed class NthRequestGate(string tableName, int n) : HttpPipelinePolicy
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _seen;

    /// <summary>Completes when the held request arrives.</summary>
    public Task Reached => _reached.Task;

    /// <summary>A table service client whose <paramref name="n"/>th request to <paramref name="tableName"/> waits for the gate.</summary>
    public static (TableServiceClient Client, NthRequestGate Gate) Client(string connectionString, string tableName, int n)
    {
        NthRequestGate gate = new(tableName, n);
        TableClientOptions options = new() { Retry = { MaxRetries = 0 } };
        options.AddPolicy(gate, HttpPipelinePosition.PerCall);
        return (new TableServiceClient(connectionString, options), gate);
    }

    /// <summary>The name that counts entity-group transactions instead of one table's requests.</summary>
    public const string Batch = "$batch";

    /// <summary>A table service client that passes every request through each of <paramref name="gates"/>.</summary>
    public static TableServiceClient Client(string connectionString, params NthRequestGate[] gates)
    {
        ArgumentNullException.ThrowIfNull(gates);
        TableClientOptions options = new() { Retry = { MaxRetries = 0 } };
        foreach (NthRequestGate gate in gates)
        {
            options.AddPolicy(gate, HttpPipelinePosition.PerCall);
        }

        return new TableServiceClient(connectionString, options);
    }

    /// <summary>Lets the held request through.</summary>
    public void Release() => _open.TrySetResult();

    public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline) =>
        ProcessAsync(message, pipeline).AsTask().GetAwaiter().GetResult();

    public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
    {
        ArgumentNullException.ThrowIfNull(message);
        string path = message.Request.Uri.Path;
        bool toTable = path.Contains("/" + tableName + "(", StringComparison.Ordinal) || path.EndsWith("/" + tableName, StringComparison.Ordinal);
        if (toTable && Interlocked.Increment(ref _seen) == n)
        {
            _reached.TrySetResult();
            await _open.Task.WaitAsync(message.CancellationToken);
        }

        await ProcessNextAsync(message, pipeline);
    }
}
