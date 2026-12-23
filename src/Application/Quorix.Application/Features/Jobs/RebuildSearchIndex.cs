// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Medino;
using Quorix.Application.Results;

namespace Quorix.Application.Features.Jobs;

/// <summary>
/// Operator job: writes the search index rows of every stored thesis, strategy and learning. Safe while publishing
/// continues, because it only writes each item's latest version and never deletes. Start it after the first deploy and
/// after a change of <see cref="Search.SearchWords.RulesVersion"/> or of the vocabulary, which also makes an unfinished
/// pass start over; start it again until it finishes.
/// </summary>
/// <param name="FromStart">
/// Forgets the position of an unfinished pass, so that items it already went by are indexed again: to repair items, for
/// instance after accepted writes reached the poison queue. Only for the first run of a pass; the next ones resume.
/// </param>
public sealed record RebuildSearchIndex(bool FromStart = false) : IRequest<QxResult<JobRun>>;
