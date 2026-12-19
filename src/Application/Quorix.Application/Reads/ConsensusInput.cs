// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Nodes;

namespace Quorix.Application.Reads;

/// <summary>One visible thesis version (the latest) on an instrument, as consensus sees it.</summary>
/// <param name="Thesis">The latest version.</param>
/// <param name="Author">Its author, as readers may see it.</param>
/// <param name="Quarantined">True while the thesis is under a content quarantine.</param>
/// <param name="Open">True until it expires or a kill criterion is met.</param>
public sealed record ConsensusInput(Thesis Thesis, PublicAuthor Author, bool Quarantined, bool Open);
