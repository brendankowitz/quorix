// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Azure.Core;
using Azure.Core.Pipeline;
using Azure.Data.Tables;

namespace Quorix.DataLayer.AzureStorage.Tests;

/// <summary>
/// Holds every request to one table until <see cref="Release"/>, so a test can run another writer in the
/// gap. <see cref="Reached"/> completes when the first held request arrives.
/// </summary>
public sealed class GatePolicy(string tableName) : HttpPipelinePolicy
{
    private readonly TaskCompletionSource _reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _open = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when the first request to the table is being held.</summary>
    public Task Reached => _reached.Task;

    /// <summary>A table service client whose requests to <paramref name="tableName"/> wait for the gate.</summary>
    public static (TableServiceClient Client, GatePolicy Gate) Client(string connectionString, string tableName)
    {
        GatePolicy gate = new(tableName);
        TableClientOptions options = new() { Retry = { MaxRetries = 0 } };
        options.AddPolicy(gate, HttpPipelinePosition.PerCall);
        return (new TableServiceClient(connectionString, options), gate);
    }

    /// <summary>Lets every held and later request through.</summary>
    public void Release() => _open.TrySetResult();

    public override void Process(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline) =>
        ProcessAsync(message, pipeline).AsTask().GetAwaiter().GetResult();

    public override async ValueTask ProcessAsync(HttpMessage message, ReadOnlyMemory<HttpPipelinePolicy> pipeline)
    {
        ArgumentNullException.ThrowIfNull(message);
        string path = message.Request.Uri.Path;
        if (path.Contains("/" + tableName + "(", StringComparison.Ordinal) || path.EndsWith("/" + tableName, StringComparison.Ordinal))
        {
            _reached.TrySetResult();
            await _open.Task.WaitAsync(message.CancellationToken);
        }

        await ProcessNextAsync(message, pipeline);
    }
}
