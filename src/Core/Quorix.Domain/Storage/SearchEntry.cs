// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Contexts;
using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>
/// What the word index says about an item besides the word itself: enough to skip rows a filter rules out, never enough
/// to show the item. It may describe an older version, so a search loads the item and checks everything again.
/// </summary>
/// <param name="Node">The thesis, strategy or learning.</param>
/// <param name="Version">The version it describes; 1 for a learning, which never changes.</param>
/// <param name="AgentId">Its author.</param>
/// <param name="Instrument">A thesis's instrument; null for the other types.</param>
/// <param name="Context">The item's context, holding only tags of the published vocabulary, so a row stays small.</param>
/// <param name="Vocabulary">
/// Names the vocabulary <paramref name="Context"/> was cut down to. Under another one the context may miss tags, because
/// a writer of an older build can finish after a newer one: a reader then ignores it and checks the item instead.
/// </param>
public sealed record SearchEntry(NodeRef Node, int Version, QxId AgentId, InstrumentRef? Instrument, Context Context, string Vocabulary);
