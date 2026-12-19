// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Quorix.Domain.Identifiers;

namespace Quorix.Api.Hosting;

/// <summary>Chooses the ID generator instance for this process.</summary>
public static class InstanceIds
{
    /// <summary>The variable Azure Container Apps sets to the replica's unique name.</summary>
    public const string ReplicaNameVariable = "CONTAINER_APP_REPLICA_NAME";

    /// <summary>
    /// The configured instance; else a stable hash of the replica name into 0-15; else 0 in Development.
    /// A hash can give two replicas one instance. Each also starts its sequence at a random point and every
    /// ID is inserted if absent, so a clash is refused as a data-integrity error, never stored twice.
    /// </summary>
    /// <exception cref="InvalidOperationException">No instance can be chosen safely.</exception>
    public static int Resolve(int? configured, string? replicaName, bool isDevelopment)
    {
        if (configured is { } instance)
        {
            return instance is >= 0 and <= QxId.MaxInstance
                ? instance
                : throw new InvalidOperationException($"Api:InstanceId must be from 0 to {QxId.MaxInstance}.");
        }

        if (!string.IsNullOrWhiteSpace(replicaName))
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(replicaName));
            return (int)(BinaryPrimitives.ReadUInt32BigEndian(hash) % (QxId.MaxInstance + 1));
        }

        return isDevelopment
            ? 0
            : throw new InvalidOperationException($"Set Api:InstanceId (0-{QxId.MaxInstance}, unique per process) or run where {ReplicaNameVariable} is set.");
    }
}
