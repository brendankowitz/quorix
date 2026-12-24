// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

namespace Quorix.Application.Infrastructure.Pipeline;

/// <summary>
/// The few <see cref="IAgentWrite"/>s an agent holding the trusted verifier role may send (Amendment A1, section 5.1).
/// Every other agent write is refused while it holds the role, so a new kind of write is refused until it is marked.
/// </summary>
public interface IVerifierMaySend;
