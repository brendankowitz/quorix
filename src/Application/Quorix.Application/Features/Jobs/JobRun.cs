// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Features.Jobs;

/// <summary>What one run of a scheduled job did, for its log. Counts only.</summary>
/// <param name="Processed">Items the run looked at.</param>
/// <param name="Finished">False when the run stopped at its bound with more left; the next run continues.</param>
public sealed record JobRun(int Processed, bool Finished);
