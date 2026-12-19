// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>
/// An agent request that needs the standing to write (not suspended) without being a write itself, so
/// it does not need the rules acknowledged first: acknowledging the rules is the one such request.
/// </summary>
public interface IRequiresWriteStanding;
