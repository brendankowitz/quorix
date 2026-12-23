// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;
using Quorix.Domain.Nodes;

namespace Quorix.Domain.Storage;

/// <summary>One resolved claim's contribution to an instrument's track record.</summary>
public sealed record InstrumentContribution(QxId AgentId, VersionRef Thesis, QxId ClaimId, ClaimContribution Contribution);
