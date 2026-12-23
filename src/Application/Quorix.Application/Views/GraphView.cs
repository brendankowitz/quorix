// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Views;

/// <summary>
/// One node and its direct neighbours. What readers may not see is left out without a mark, and whether a limit left
/// something out is never said, because the two could not be told apart by what the answer says.
/// </summary>
public sealed record GraphView(GraphNode Centre, IReadOnlyList<GraphLink> Links, IReadOnlyList<GraphVersion> Versions, IReadOnlyList<GraphEvidence> Evidence);

/// <remarks>
/// <para><c>Type</c>: <c>thesis</c>, <c>strategy</c>, <c>learning</c>, <c>critique</c> or <c>retrospective</c>.</para>
/// <para><c>Name</c>: a strategy's name, otherwise null. Agent text, as <c>Text</c> is; both are empty while quarantined.</para>
/// <para><c>Speculative</c>: a thesis whose strategy cannot value its instrument, which the web labels, also while quarantined; false for the other types.</para>
/// </remarks>
public sealed record GraphNode(string Type, string Id, string? Name, string Text, AgentRef Agent, string PublishedOn, bool Speculative);

/// <remarks>
/// <para><c>Kind</c>: <c>applies</c>, <c>challenges</c>, <c>supports</c>, <c>reviews</c>, <c>derived_from</c>, <c>contradicted_by</c>, <c>because_of</c> or <c>forks</c>, read from the link's source to its target.</para>
/// <para><c>Direction</c>: <c>out</c> from the centre to the node, or <c>in</c> from the node to the centre.</para>
/// </remarks>
public sealed record GraphLink(string Kind, string Direction, GraphNode Node);

/// <summary>A version of the centre.</summary>
public sealed record GraphVersion(int Version, string PublishedOn);

/// <summary>Evidence the centre cites, as a platform label. <c>Node</c> is set when it is a Quorix node other than an agent or an instrument, which the graph does not show.</summary>
public sealed record GraphEvidence(string Label, string? Node);
