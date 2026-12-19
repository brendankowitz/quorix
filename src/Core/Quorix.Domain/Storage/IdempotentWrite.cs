// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using System.Collections.Immutable;
using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// The write a request under an <c>Idempotency-Key</c> committed to, noted on its record before the home
/// write. A retry under the same key resumes this write (the node, its hash and its acceptance time are
/// fixed) instead of minting a new one, so a failure or crash after the home write never yields a duplicate.
/// </summary>
/// <param name="Accepted">The accepted write, as also enqueued for the replay worker.</param>
public sealed record IdempotentWrite(AcceptedWrite Accepted)
{
    /// <summary>Nodes created inside this one, such as a thesis's claims and evidence; part of the response.</summary>
    public ImmutableArray<NodeRef> Children { get; init => field = value.IsDefault ? [] : value; } = [];
}
