// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job: writes the search index rows of every stored thesis, strategy and learning. Safe while publishing
/// continues, because it only writes each item's latest version and never deletes. Start it after the first deploy,
/// after a change of <see cref="Search.SearchWords.RulesVersion"/> or of the vocabulary, and when accepted writes
/// reached the poison queue; start it again until it finishes.
/// </summary>
public sealed record RebuildSearchIndex : IRequest<QxResult<JobRun>>;
