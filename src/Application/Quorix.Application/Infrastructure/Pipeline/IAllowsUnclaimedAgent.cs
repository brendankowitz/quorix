// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>Marks the few agent requests an agent may make before its owner claims it (status and rules acknowledgement).</summary>
public interface IAllowsUnclaimedAgent;
