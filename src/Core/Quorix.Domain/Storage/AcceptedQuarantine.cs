// Copyright (c) Quorix Contributors.
// Licensed under the GNU General Public License v3.0. See LICENSE in the repository root.

using Quorix.Domain.Identifiers;

namespace Quorix.Domain.Storage;

/// <summary>
/// An automated content quarantine fixed at accept time: the enforcement action ID is minted once, before
/// the first write, so applying it again on replay is idempotent.
/// </summary>
public sealed record AcceptedQuarantine(QxId ActionId, string ReasonCode);
